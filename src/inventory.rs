use crate::resource_id::ResourceId;
use anyhow::{Context, Result, anyhow, ensure};
use serde::{Deserialize, Serialize};
use std::{
    collections::{BTreeMap, HashSet},
    fs::File,
    io::{Read, Write},
    path::Path,
};

const MAX_BYTES: usize = 16 * 1024 * 1024;
const MAX_ROWS: usize = 25_000;

#[derive(Deserialize)]
struct Input {
    id: String,
    location: Option<String>,
    tags: Option<BTreeMap<String, String>>,
}

#[derive(Deserialize)]
struct Page {
    #[serde(alias = "value")]
    data: Vec<Input>,
    #[serde(alias = "totalRecords")]
    total_records: Option<usize>,
    #[serde(alias = "skipToken", alias = "$skipToken", alias = "nextLink")]
    skip_token: Option<String>,
    #[serde(alias = "resultTruncated")]
    result_truncated: Option<serde_json::Value>,
}

#[derive(Serialize, Debug)]
#[serde(rename_all = "camelCase")]
pub struct Resource {
    pub id: String,
    pub name: String,
    #[serde(rename = "type")]
    pub kind: String,
    pub resource_group: String,
    pub subscription_id: String,
    pub location: String,
    pub tags: BTreeMap<String, String>,
    #[serde(skip)]
    search: String,
}

impl Resource {
    fn from_input(row: Input) -> Result<Self> {
        let parsed = ResourceId::parse(&row.id).map_err(|e| anyhow!(e))?;
        let location = row.location.unwrap_or_default().trim().to_owned();
        ensure!(
            location.len() <= 256 && !location.chars().any(char::is_control),
            "Invalid location."
        );
        let tags = row.tags.unwrap_or_default();
        ensure!(
            tags.len() <= 50
                && tags
                    .iter()
                    .all(|(k, v)| { !k.trim().is_empty() && k.len() <= 2048 && v.len() <= 2048 }),
            "Expected up to 50 tags with nonempty keys and up to 2,048 bytes per field."
        );
        let mut search = format!("{}\n{}\n{}", parsed.id, parsed.kind, location);
        for (key, value) in &tags {
            search.push('\n');
            search.push_str(key);
            search.push('=');
            search.push_str(value);
        }
        Ok(Self {
            id: parsed.id.into(),
            name: parsed.name.into(),
            kind: parsed.kind,
            resource_group: parsed.group.into(),
            subscription_id: parsed.subscription.into(),
            location,
            tags,
            search: search.to_lowercase(),
        })
    }
}

pub struct Snapshot {
    pub resources: Vec<Resource>,
    pub partial: bool,
}

impl Snapshot {
    pub fn open(path: &Path) -> Result<Self> {
        let mut data = Vec::new();
        let file = File::open(path).context("Cannot open this file")?;
        ensure!(
            file.metadata()?.is_file(),
            "Select a JSON file, not a folder."
        );
        file.take(MAX_BYTES as u64 + 1).read_to_end(&mut data)?;
        Self::parse(&data)
    }

    pub fn parse(data: &[u8]) -> Result<Self> {
        ensure!(
            data.len() <= MAX_BYTES,
            "Export a smaller file (16 MiB maximum)."
        );
        let data = data.strip_prefix(b"\xef\xbb\xbf").unwrap_or(data);
        let data = std::str::from_utf8(data)
            .context("Save the export as UTF-8 JSON")?
            .trim();
        let (rows, partial) = if data.starts_with('[') {
            (serde_json::from_str::<Vec<Input>>(data)?, false)
        } else {
            let page: Page = serde_json::from_str(data).context(
                "Expected a JSON array, a Resource Graph data page or an ARM value page",
            )?;
            let partial = page.total_records.is_some_and(|n| n > page.data.len())
                || page.skip_token.is_some_and(|s| !s.is_empty())
                || page.result_truncated.is_some_and(|v| {
                    v == true || v.as_str().is_some_and(|s| s.eq_ignore_ascii_case("true"))
                });
            (page.data, partial)
        };
        ensure!(
            rows.len() <= MAX_ROWS,
            "Export at most {MAX_ROWS} rows at once."
        );
        let mut resources = Vec::with_capacity(rows.len());
        let mut seen = HashSet::with_capacity(rows.len());
        for (i, row) in rows.into_iter().enumerate() {
            let number = i + 1;
            let item = Resource::from_input(row).with_context(|| format!("Resource {number}"))?;
            ensure!(
                seen.insert(item.id.to_ascii_lowercase()),
                "Duplicate resource ID in row {number}."
            );
            resources.push(item);
        }
        resources.sort_by_cached_key(|r| r.name.to_lowercase());
        Ok(Self { resources, partial })
    }
}

#[derive(Clone, Copy, Default, PartialEq, Eq)]
pub enum Dimension {
    #[default]
    Kind,
    Location,
    Subscription,
    ResourceGroup,
}

impl Dimension {
    pub fn value(self, r: &Resource) -> &str {
        match self {
            Self::Kind => &r.kind,
            Self::Location => &r.location,
            Self::Subscription => &r.subscription_id,
            Self::ResourceGroup => &r.resource_group,
        }
    }

    pub fn counts(self, resources: &[Resource], matches: &[usize]) -> Vec<(String, usize)> {
        let mut totals = BTreeMap::new();
        for &i in matches {
            let value = self.value(&resources[i]);
            let (_, count) = totals
                .entry(value.to_ascii_lowercase())
                .or_insert_with(|| (value.to_owned(), 0));
            *count += 1;
        }
        let mut totals: Vec<_> = totals.into_values().collect();
        totals.sort_by_key(|&(_, count)| std::cmp::Reverse(count));
        totals
    }
}

#[derive(Default)]
pub struct Filter {
    pub query: String,
    pub untagged: bool,
    pub scope: Option<(Dimension, String)>,
}

impl Filter {
    pub fn apply(&self, resources: &[Resource]) -> Vec<usize> {
        let query = self.query.trim().to_lowercase();
        resources
            .iter()
            .enumerate()
            .filter_map(|(i, row)| {
                (self
                    .scope
                    .as_ref()
                    .is_none_or(|(group, value)| group.value(row).eq_ignore_ascii_case(value))
                    && (!self.untagged || row.tags.is_empty())
                    && row.search.contains(&query))
                .then_some(i)
            })
            .collect()
    }
}

pub fn export(path: &Path, snapshot: &Snapshot, matches: &[usize]) -> Result<()> {
    ensure!(
        !matches.is_empty(),
        "There are no matching resources to export."
    );
    let selected: Vec<_> = matches.iter().map(|&i| &snapshot.resources[i]).collect();
    let data = serde_json::to_vec(&selected)?;
    ensure!(
        data.len() <= MAX_BYTES,
        "Filter to fewer rows so the export fits in 16 MiB."
    );
    let directory = path.parent().context("Choose a destination folder.")?;
    let mut temp = tempfile::NamedTempFile::new_in(directory)?;
    temp.write_all(&data)?;
    temp.as_file().sync_all()?;
    temp.persist_noclobber(path)
        .context("Choose a new, writable file name")?;
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use serde_json::json;

    fn rows() -> serde_json::Value {
        let group =
            "/subscriptions/00000000-0000-0000-0000-000000000001/resourceGroups/Team/providers";
        json!([
            {"id":format!("{group}/Microsoft.Storage/storageAccounts/backup"), "location":"eastus", "tags":null},
            {"id":format!("{group}/Microsoft.Web/sites/app/slots/alpha"), "location":"EastUS", "tags":{"Stage":"Test"}, "properties":{"internal":"omit me"}},
            {"id":format!("{group}/Microsoft.Web/sites/api"), "location":"westus"}
        ])
    }

    #[test]
    fn recognizes_cli_arm_and_graph_pages_without_silent_truncation() -> Result<()> {
        let array = rows();
        let content = format!("\u{feff} {array}");
        let full = Snapshot::parse(content.as_bytes())?;
        assert!(!full.partial);
        assert_eq!(full.resources[0].name, "alpha");
        assert_eq!(full.resources[0].kind, "Microsoft.Web/sites/slots");
        for partial in [
            json!({"data":array, "total_records":10}),
            json!({"data":array, "resultTruncated":"True"}),
            json!({"data":array, "skipToken":"more"}),
            json!({"value":array, "nextLink":"next"}),
        ] {
            let page = Snapshot::parse(&serde_json::to_vec(&partial)?)?;
            assert!(page.partial);
            assert_eq!(page.resources.len(), 3);
        }
        Ok(())
    }

    #[test]
    fn breakdown_and_search_compose_without_double_counting() -> Result<()> {
        let snapshot = Snapshot::parse(&serde_json::to_vec(&rows())?)?;
        let items = &snapshot.resources;
        let mut filter = Filter::default();
        let counts = Dimension::Location.counts(items, &filter.apply(items));
        assert_eq!(counts[0].1, 2);
        filter.scope = Some((Dimension::Location, counts[0].0.clone()));
        filter.query = " STAGE=test ".into();
        assert_eq!(filter.apply(items), [0]);
        filter.untagged = true;
        assert!(filter.apply(items).is_empty());
        filter.query.clear();
        let visible = filter.apply(items);
        assert_eq!(visible.len(), 1);
        assert_eq!(items[visible[0]].name, "backup");
        Ok(())
    }

    #[test]
    fn reopens_exported_selection_but_never_overwrites_or_copies_properties() -> Result<()> {
        let dir = tempfile::tempdir()?;
        let out = dir.path().join("only-alpha.json");
        let snapshot = Snapshot::parse(&serde_json::to_vec(&rows())?)?;
        export(&out, &snapshot, &[0])?;
        assert!(export(&out, &snapshot, &[1, 2]).is_err());
        let opened = Snapshot::open(&out)?;
        assert_eq!(opened.resources.len(), 1);
        assert_eq!(opened.resources[0].tags["Stage"], "Test");
        assert!(!std::fs::read_to_string(&out)?.contains("omit me"));
        Ok(())
    }

    #[test]
    fn rejects_invalid_or_ambiguous_inventories() {
        let duplicate = json!([{"id":"/providers/Contoso.Service/items/a"},{"id":"/providers/contoso.service/items/A/"}]);
        for invalid in [
            duplicate,
            json!({"error":"not a list"}),
            json!([{"id":"not an ID"}]),
            json!([{"id":"/providers/Contoso.Service/items/a","tags":{"owner":42}}]),
        ] {
            assert!(Snapshot::parse(&serde_json::to_vec(&invalid).unwrap()).is_err());
        }
        assert!(Snapshot::parse(&vec![b' '; MAX_BYTES + 1]).is_err());
    }
}

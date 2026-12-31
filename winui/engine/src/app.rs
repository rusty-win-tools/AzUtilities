#[path = "local.rs"]
mod local;

use anyhow::{Context, Result, bail, ensure};
use rusty_azutilities_engine::{
    inventory::{self, Dimension, Filter, Resource, Snapshot},
    resource_id::{ResourceId, graph_command},
};
use serde_json::{Value, json};
use std::path::Path;

const PAGE: usize = 80;

#[derive(Default)]
pub struct Engine {
    file: String,
    snapshot: Option<Snapshot>,
    filter: Filter,
    matched: Vec<usize>,
    revision: u64,
}

#[derive(serde::Serialize)]
struct Summary<'a> {
    ordinal: usize,
    id: &'a str,
    name: &'a str,
    kind: &'a str,
    region: &'a str,
    group: &'a str,
    tags: usize,
}

fn dimension(value: &Value) -> Result<Dimension> {
    match value.as_str() {
        Some("Type") => Ok(Dimension::Kind),
        Some("Region") => Ok(Dimension::Location),
        Some("Group name") => Ok(Dimension::ResourceGroup),
        Some("Subscription") => Ok(Dimension::Subscription),
        _ => bail!("Choose a breakdown category."),
    }
}

fn page_number(request: &Value, len: usize) -> Result<(usize, usize)> {
    let pages = len.div_ceil(PAGE).max(1);
    let page = usize::try_from(request["page"].as_u64().unwrap_or_default())?;
    ensure!(page < pages, "Choose a page from the current selection.");
    Ok((page, pages))
}

fn path(r: &Value) -> Result<&Path> {
    Ok(Path::new(
        r["path"].as_str().context("Choose a local inventory.")?,
    ))
}

fn input_path(r: &Value) -> Result<&Path> {
    if let Some(paths) = r.get("paths") {
        let Some([file]) = paths.as_array().map(Vec::as_slice) else {
            bail!("Choose one local inventory file.");
        };
        ensure!(r.get("path").is_none(), "Choose one local inventory file.");
        return Ok(Path::new(
            file.as_str().context("Choose a local inventory.")?,
        ));
    }
    path(r)
}

impl Engine {
    fn filter(&mut self, filter: Filter) -> Result<()> {
        let resources = &self
            .snapshot
            .as_ref()
            .context("Open an inventory first.")?
            .resources;
        self.matched = filter.apply(resources);
        self.filter = filter;
        self.revision += 1;
        Ok(())
    }

    fn list(&self, r: &Value) -> Result<Value> {
        let snapshot = self
            .snapshot
            .as_ref()
            .context("Open a local inventory file.")?;
        let (page, pages) = page_number(r, self.matched.len())?;
        let rows: Vec<_> = self
            .matched
            .iter()
            .enumerate()
            .skip(page * PAGE)
            .take(PAGE)
            .map(|(ordinal, &index)| {
                let item = &snapshot.resources[index];
                Summary {
                    ordinal,
                    id: &item.id,
                    name: &item.name,
                    kind: &item.kind,
                    region: &item.location,
                    group: &item.resource_group,
                    tags: item.tags.len(),
                }
            })
            .collect();
        let counts = self
            .matched
            .iter()
            .filter(|&&i| snapshot.resources[i].tags.is_empty())
            .count();
        let group = self.filter.scope.as_ref().map(|(dimension, value)| {
            let category = match dimension {
                Dimension::Kind => "Type",
                Dimension::Location => "Region",
                Dimension::ResourceGroup => "Group name",
                Dimension::Subscription => "Subscription",
            };
            json!({"dimension":category,"value":value})
        });
        Ok(json!({
            "revision":self.revision, "file":self.file, "partial":snapshot.partial,
            "total":snapshot.resources.len(), "matches":self.matched.len(), "withoutTags":counts,
            "query":self.filter.query, "untagged":self.filter.untagged, "scope":group,
            "page":page, "pages":pages, "rows":rows
        }))
    }

    fn item<'a>(&self, snapshot: &'a Snapshot, r: &Value) -> Result<&'a Resource> {
        let ordinal = usize::try_from(
            r["ordinal"]
                .as_u64()
                .context("Select a resource from the file.")?,
        )?;
        let index = *self
            .matched
            .get(ordinal)
            .context("Select a matching resource.")?;
        Ok(&snapshot.resources[index])
    }

    fn inspect(&self, id: &str, r: &Value) -> Result<Value> {
        let mut parsed = ResourceId::parse(id).map_err(anyhow::Error::msg)?;
        let depth = r
            .get("depth")
            .map_or(Some(0), Value::as_u64)
            .context("Choose a parent level.")?;
        for _ in 0..depth {
            ensure!(!parsed.parent.is_empty(), "This ID has no higher parent.");
            parsed = ResourceId::parse(parsed.parent).map_err(anyhow::Error::msg)?;
        }
        let found = self.snapshot.as_ref().and_then(|snapshot| {
            snapshot
                .resources
                .iter()
                .position(|row| row.id.eq_ignore_ascii_case(parsed.id))
        });
        let ordinal = found.and_then(|index| self.matched.iter().position(|&i| i == index));
        Ok(json!({
            "id":parsed.id,"name":parsed.name,"kind":parsed.kind,"subscription":parsed.subscription,
            "group":parsed.group,"provider":parsed.provider,"parent":parsed.parent,
            "inFile":self.snapshot.as_ref().map(|_|found.is_some()), "depth":depth,
            "ordinal":ordinal, "page":ordinal.map(|i| i / PAGE)
        }))
    }

    pub fn handle(&mut self, r: &Value) -> Result<Value> {
        let op = r["op"].as_str().context("Choose an inventory action.")?;
        if op == "parseId" {
            return self.inspect(r["id"].as_str().context("Enter a resource ID.")?, r);
        }
        if op == "query" {
            let subscription = r["subscription"]
                .as_str()
                .context("Enter a subscription GUID.")?;
            let limit = r["limit"]
                .as_u64()
                .and_then(|n| u32::try_from(n).ok())
                .context("Enter a whole page size from 1 to 1,000.")?;
            let command = graph_command(subscription, limit).map_err(anyhow::Error::msg)?;
            return Ok(json!(command));
        }
        if op == "open" {
            let file = input_path(r)?;
            let _guards = local::guard(file, true)?;
            let next = Snapshot::open(file)?;
            self.file = file
                .file_name()
                .context("Choose a JSON file.")?
                .to_string_lossy()
                .into_owned();
            self.snapshot = Some(next);
            self.filter(Filter::default())?;
            return self.list(&Value::Null);
        }
        ensure!(
            r["revision"] == self.revision,
            "The inventory or filters changed. Review the current selection."
        );
        let snapshot = self
            .snapshot
            .as_ref()
            .context("Open a local inventory first.")?;
        match op {
            "close" => {
                *self = Self {
                    revision: self.revision + 1,
                    ..Default::default()
                };
                Ok(json!(true))
            }
            "filter" => {
                let query = r["query"].as_str().unwrap_or_default().trim().to_owned();
                ensure!(query.len() <= 4096, "Search up to 4 KiB of text.");
                let scope = if r["dimension"].is_null() {
                    None
                } else {
                    let value = r["value"].as_str().context("Choose a group.")?;
                    ensure!(value.len() <= 2048, "Group value is too long.");
                    Some((dimension(&r["dimension"])?, value.to_owned()))
                };
                self.filter(Filter {
                    query,
                    untagged: r["untagged"] == true,
                    scope,
                })?;
                self.list(&Value::Null)
            }
            "list" => self.list(r),
            "detail" => Ok(json!(self.item(snapshot, r)?)),
            "breakdown" => {
                let groups = dimension(&r["dimension"])?.counts(&snapshot.resources, &self.matched);
                let (page, pages) = page_number(r, groups.len())?;
                let rows: Vec<_> = groups.iter().skip(page*PAGE).take(PAGE).map(|(value,count)| {
                    json!({"value":value,"count":count,"percent":*count as f64 * 100.0 / self.matched.len() as f64})
                }).collect();
                Ok(json!({"count":groups.len(),"page":page,"pages":pages,"rows":rows}))
            }
            "inspect" => self.inspect(&self.item(snapshot, r)?.id, r),
            "export" => {
                let out = path(r)?;
                let _guards = local::guard(out, false)?;
                inventory::export(out, snapshot, &self.matched)?;
                Ok(json!(self.matched.len()))
            }
            _ => bail!("Unsupported offline inventory action."),
        }
    }
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::{fs, io::Write, path::PathBuf};

    struct Fixture(PathBuf);
    impl Drop for Fixture {
        fn drop(&mut self) {
            fs::remove_file(&self.0).unwrap();
        }
    }

    fn fixture(name: &str, data: &[u8]) -> Fixture {
        let path = PathBuf::from(env!("CARGO_MANIFEST_DIR"))
            .join("src")
            .join(format!("{name}-{}.json", std::process::id()));
        fs::File::create_new(&path)
            .unwrap()
            .write_all(data)
            .unwrap();
        Fixture(path)
    }

    #[test]
    fn partial_inventory_survives_failed_replacement_and_parent_inspection_is_local() {
        let valid = fixture("partial", br#"{"data":[{"id":"/providers/Example.Web/sites/a/slots/test","tags":{"Stage":"Test"}}],"skipToken":"more"}"#);
        let bad = fixture("bad", br#"[{"id":"invalid"}]"#);
        let mut engine = Engine::default();
        let page = engine
            .handle(&json!({"op":"open","paths":[valid.0]}))
            .unwrap();
        assert_eq!(page["partial"], true);
        assert!(!page.to_string().contains("skipToken"));
        assert!(engine.handle(&json!({"op":"open","path":bad.0})).is_err());
        for paths in [
            json!([]),
            json!([valid.0, bad.0]),
            json!([valid.0.parent()]),
        ] {
            assert!(engine.handle(&json!({"op":"open","paths":paths})).is_err());
        }
        let parent = engine
            .handle(&json!({"op":"inspect","revision":page["revision"],"ordinal":0,"depth":1}))
            .unwrap();
        assert_eq!(parent["id"], "/providers/Example.Web/sites/a");
        assert_eq!(parent["inFile"], false);
    }

    #[test]
    fn standalone_resource_navigation_and_command_formatting_need_no_inventory() {
        let mut e = Engine::default();
        let subscription = "00000000-0000-0000-0000-000000000001";
        let id = format!(
            "/subscriptions/{subscription}/resourceGroups/lab/providers/Example.Web/sites/root/slots/blue"
        );
        let info = e
            .handle(&json!({"op":"parseId","id":id,"depth":1}))
            .unwrap();
        assert_eq!(info["name"], "root");
        assert!(info["inFile"].is_null());
        assert_eq!(info["subscription"], subscription);
        assert!(
            e.handle(&json!({"op":"parseId","id":id,"depth":4}))
                .is_err()
        );
        assert!(
            e.handle(&json!({"op":"parseId","id":"https://example.invalid"}))
                .is_err()
        );
        let command = e
            .handle(&json!({"op":"query","subscription":info["subscription"],"limit":25}))
            .unwrap();
        assert!(command.as_str().unwrap().ends_with(&format!(
            "--subscriptions {subscription} --first 25 --output json"
        )));
        for limit in [json!(0), json!(1001), json!(2.5), json!(u64::MAX)] {
            assert!(
                e.handle(&json!({"op":"query","subscription":subscription,"limit":limit}))
                    .is_err()
            );
        }
        assert!(
            e.handle(
                &json!({"op":"query","subscription":format!("{subscription} extra"),"limit":1})
            )
            .is_err()
        );
        assert!(e.snapshot.is_none());
    }

    #[test]
    fn id_lookup_distinguishes_an_excluded_resource_from_a_missing_one() {
        let data = (0..85)
            .map(|i| json!({"id":format!("/providers/Example.Web/items/{i:03}")}))
            .collect::<Vec<_>>();
        let mut e = Engine {
            snapshot: Some(Snapshot::parse(&serde_json::to_vec(&data).unwrap()).unwrap()),
            ..Default::default()
        };
        e.filter(Filter::default()).unwrap();
        let id = json!({"op":"parseId","id":"/providers/example.web/items/082"});
        let visible = e.handle(&id).unwrap();
        assert_eq!(visible["ordinal"], 82);
        assert_eq!(visible["page"], 1);
        e.handle(&json!({"op":"filter","revision":1,"query":"999"}))
            .unwrap();
        let hidden = e.handle(&id).unwrap();
        assert_eq!(hidden["inFile"], true);
        assert!(hidden["ordinal"].is_null());
        assert_eq!(
            e.handle(&json!({"op":"parseId","id":"/providers/Example.Web/items/999"}))
                .unwrap()["inFile"],
            false
        );
    }

    #[test]
    fn breakdown_and_drilldown_are_bound_to_a_filtered_revision() {
        let data = br#"[{"id":"/providers/Example.Store/items/a","location":"East"},
            {"id":"/providers/Example.Store/items/b","location":"east","tags":{"stage":"QA"}},
            {"id":"/providers/Example.Store/items/c"}]"#;
        let mut e = Engine {
            snapshot: Some(Snapshot::parse(data).unwrap()),
            ..Default::default()
        };
        let page = e
            .handle(&json!({"op":"filter","revision":0,"untagged":true}))
            .unwrap();
        assert_eq!(page["matches"], 2);
        let groups = e
            .handle(&json!({"op":"breakdown","revision":1,"dimension":"Region"}))
            .unwrap();
        assert_eq!(groups["rows"][0]["percent"], 50.0);
        let selected = e.handle(&json!({"op":"filter","revision":1,"dimension":"Region","value":"EAST","query":"stage=qa"})).unwrap();
        assert_eq!(selected["rows"][0]["name"], "b");
        assert!(
            e.handle(&json!({"op":"detail","revision":1,"ordinal":0}))
                .is_err()
        );
    }

    #[test]
    fn no_network_device_or_stream_inputs() {
        let mut e = Engine::default();
        for file in [
            r"\\host\share\list.json",
            r"C:\a.json:stream",
            r"C:\NUL.json",
            r"..\list.json",
        ] {
            assert!(e.handle(&json!({"op":"open","path":file})).is_err());
        }
    }
}

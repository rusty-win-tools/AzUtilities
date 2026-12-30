#[derive(Debug, PartialEq)]
pub struct ResourceId<'a> {
    pub id: &'a str,
    pub subscription: &'a str,
    pub group: &'a str,
    pub provider: &'a str,
    pub kind: String,
    pub name: &'a str,
    pub parent: &'a str,
}

pub fn guid(value: &str) -> bool {
    value.len() == 36
        && value.bytes().enumerate().all(|(i, b)| match i {
            8 | 13 | 18 | 23 => b == b'-',
            _ => b.is_ascii_hexdigit(),
        })
}

fn key(text: &str, expected: &str) -> bool {
    text.eq_ignore_ascii_case(expected)
}

fn prefix<'a>(id: &'a str, rest: &str) -> &'a str {
    &id[..id.len() - rest.len() - 1]
}

impl<'a> ResourceId<'a> {
    pub fn parse(input: &'a str) -> Result<Self, &'static str> {
        let input = input.trim();
        let id = input.strip_suffix('/').unwrap_or(input);
        if id.len() > 2048 || id.contains(['\\', '#', '?']) || id.chars().any(char::is_control) {
            return Err("Use a resource ID without a URL, query, or fragment (up to 2,048 bytes).");
        }
        let path = id
            .strip_prefix('/')
            .ok_or("Start with /subscriptions/ or /providers/.")?;
        let parts: Vec<_> = path.split('/').collect();
        if parts
            .iter()
            .any(|s| s.is_empty() || s.trim() != *s || matches!(*s, "." | ".."))
        {
            return Err("A path segment is empty, padded, or relative.");
        }
        let mut at = 0;
        let mut result = Self {
            id,
            subscription: "",
            group: "",
            provider: "",
            kind: String::new(),
            name: "",
            parent: "",
        };
        if key(parts[0], "subscriptions") {
            let sub = *parts
                .get(1)
                .filter(|s| guid(s))
                .ok_or("Expected a subscription GUID.")?;
            result.subscription = sub;
            result.name = sub;
            result.kind = "Microsoft.Resources/subscriptions".into();
            at = 2;
            if parts.get(at).is_some_and(|s| key(s, "resourceGroups")) {
                result.group = parts.get(3).ok_or("Expected the resource group name.")?;
                result.name = result.group;
                result.parent = prefix(id, &parts[at..].join("/"));
                result.kind.push_str("/resourceGroups");
                at = 4;
            }
            if at == parts.len() {
                return Ok(result);
            }
        }
        while at < parts.len() {
            if !key(parts[at], "providers") {
                return Err("Expected /providers/{namespace}/{type}/{name}.");
            }
            let namespace = *parts.get(at + 1).ok_or("Missing provider namespace.")?;
            if !namespace.contains('.')
                || !namespace
                    .bytes()
                    .all(|c| c.is_ascii_alphanumeric() || matches!(c, b'.' | b'-' | b'_'))
            {
                return Err("Use a provider namespace such as Microsoft.Storage.");
            }
            result.provider = namespace;
            result.kind = namespace.into();
            let mut parent = at;
            at += 2;
            loop {
                let pair = parts
                    .get(at..at + 2)
                    .ok_or("Every resource type needs a name, including child resources.")?;
                result.kind.push('/');
                result.kind.push_str(pair[0]);
                result.name = pair[1];
                at += 2;
                if at == parts.len() {
                    result.parent = prefix(id, &parts[parent..].join("/"));
                    return Ok(result);
                }
                if key(parts[at], "providers") {
                    break;
                }
                parent = at;
            }
        }
        Err("Missing resource path.")
    }
}

pub fn graph_command(subscription: &str, limit: u32) -> Result<String, &'static str> {
    let sub = subscription.trim();
    if !guid(sub) {
        return Err("Enter a subscription GUID to scope the command.");
    }
    if !(1..=1000).contains(&limit) {
        return Err("Select between 1 and 1,000 rows per page.");
    }
    Ok(format!(
        "az graph query -q \"Resources | project id, name, type, resourceGroup, subscriptionId, location, tags | order by id asc\" --subscriptions {sub} --first {limit} --output json"
    ))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn nested_and_extension_scopes() {
        let root = "/subscriptions/00000000-0000-0000-0000-000000000001/resourceGroups/My Group";
        let network = format!("{root}/providers/Microsoft.Network/virtualNetworks/vnet");
        let subnet = format!("{network}/subnets/edge");
        let child = ResourceId::parse(&subnet).unwrap();
        assert_eq!(child.name, "edge");
        assert_eq!(child.parent, network);
        assert_eq!(child.kind, "Microsoft.Network/virtualNetworks/subnets");
        assert_eq!(child.group, "My Group");
        let lock = format!("{subnet}/providers/Microsoft.Authorization/locks/test/");
        let extension = ResourceId::parse(&lock).unwrap();
        assert_eq!(extension.kind, "Microsoft.Authorization/locks");
        assert_eq!(extension.parent, subnet);
        assert_eq!(
            ResourceId::parse(root).unwrap().parent,
            root.split("/resourceGroups").next().unwrap()
        );
    }

    #[test]
    fn tenant_scope_and_malformed_paths() {
        let tenant = "/PROVIDERS/Microsoft.Management/managementGroups/demo";
        let group = ResourceId::parse(tenant).unwrap();
        assert_eq!(
            (group.name, group.subscription, group.parent),
            ("demo", "", "")
        );
        for bad in [
            "",
            "/",
            "/subscriptions/not-an-id",
            "/providers/Missing.Type/a",
            "/providers/Missing.Type/a/b/c",
            "/providers/Missing.Type/a/b?x",
            "/providers/Missing.Type//b",
            "/providers/Missing.Type/a/../b/c",
        ] {
            assert!(ResourceId::parse(bad).is_err(), "{bad}");
        }
    }

    #[test]
    fn template_only_accepts_a_scoped_guid() {
        let sub = "00000000-0000-0000-0000-000000000001";
        assert!(graph_command(&format!("{sub} extra"), 10).is_err());
        assert!(graph_command(sub, 1001).is_err());
        assert!(
            graph_command(sub, 50)
                .unwrap()
                .contains(&format!("--subscriptions {sub} --first 50"))
        );
    }
}

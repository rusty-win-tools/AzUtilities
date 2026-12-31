#[path = r"..\..\..\src\resource_id.rs"]
pub mod resource_id;

pub mod inventory {
    #[cfg(test)]
    use crate::fixtures as tempfile;
    include!(r"..\..\..\src\inventory.rs");
}

#[cfg(test)]
mod fixtures {
    pub use tempfile::NamedTempFile;

    pub fn tempdir() -> std::io::Result<tempfile::TempDir> {
        tempfile::Builder::new()
            .prefix("inventory-case-")
            .tempdir_in("src")
    }
}

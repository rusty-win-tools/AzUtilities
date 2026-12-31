use anyhow::{Context, Result, ensure};
use std::{
    fs::{File, OpenOptions},
    os::windows::fs::{MetadataExt, OpenOptionsExt},
    path::{Component, Path, Prefix},
};
use windows_sys::Win32::{
    Storage::FileSystem::{
        FILE_ATTRIBUTE_OFFLINE, FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS,
        FILE_ATTRIBUTE_RECALL_ON_OPEN, FILE_ATTRIBUTE_REPARSE_POINT, FILE_FLAG_BACKUP_SEMANTICS,
        FILE_FLAG_OPEN_NO_RECALL, FILE_FLAG_OPEN_REPARSE_POINT, FILE_READ_ATTRIBUTES,
        FILE_SHARE_READ, FILE_SHARE_WRITE, GetDriveTypeW,
    },
    System::WindowsProgramming::{DRIVE_FIXED, DRIVE_RAMDISK, DRIVE_REMOVABLE},
};

fn regular_segment(segment: &str) -> bool {
    if segment.ends_with(['.', ' ']) {
        return false;
    }
    let base = segment
        .split('.')
        .next()
        .unwrap_or_default()
        .trim_end()
        .to_ascii_uppercase();
    !matches!(
        base.as_str(),
        "CON" | "NUL" | "PRN" | "AUX" | "CONIN$" | "CONOUT$"
    ) && !["LPT", "COM"].iter().any(|name| {
        base.strip_prefix(name).is_some_and(|n| {
            n.chars().count() == 1
                && n.starts_with(|c: char| c.is_ascii_digit() || matches!(c, '¹' | '²' | '³'))
        })
    })
}

pub fn guard(path: &Path, reading: bool) -> Result<Vec<File>> {
    let mut parts = path.components();
    let drive = parts
        .next()
        .and_then(|p| match p {
            Component::Prefix(prefix) => match prefix.kind() {
                Prefix::Disk(letter) => Some(letter),
                _ => None,
            },
            _ => None,
        })
        .context("Choose a local drive, not a share or device.")?;
    ensure!(
        crate::store::local(path)
            && path.extension().is_some_and(|ext| ext.eq_ignore_ascii_case("json"))
            && parts.next() == Some(Component::RootDir)
            && parts.all(|part| matches!(part,Component::Normal(name) if name.to_str().is_some_and(regular_segment))),
        "Choose a regular local .json file."
    );
    let root = [drive as u16, b':' as u16, b'\\' as u16, 0];
    ensure!(
        matches!(
            unsafe { GetDriveTypeW(root.as_ptr()) },
            DRIVE_FIXED | DRIVE_REMOVABLE | DRIVE_RAMDISK
        ),
        "Choose an available local drive. Mapped drives are not supported."
    );

    // Hold non-delete-sharing handles until the read or export finishes. Never recall a placeholder.
    let chain: Vec<_> = path.ancestors().skip(usize::from(!reading)).collect();
    let mut guards = Vec::with_capacity(chain.len());
    for entry in chain.into_iter().rev() {
        let file = OpenOptions::new()
            .access_mode(FILE_READ_ATTRIBUTES)
            .share_mode(FILE_SHARE_READ | FILE_SHARE_WRITE)
            .custom_flags(
                FILE_FLAG_OPEN_REPARSE_POINT
                    | FILE_FLAG_OPEN_NO_RECALL
                    | FILE_FLAG_BACKUP_SEMANTICS,
            )
            .open(entry)
            .context("Could not open this local path.")?;
        let metadata = file.metadata()?;
        let skip = FILE_ATTRIBUTE_OFFLINE
            | FILE_ATTRIBUTE_REPARSE_POINT
            | FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS
            | FILE_ATTRIBUTE_RECALL_ON_OPEN;
        ensure!(
            metadata.file_attributes() & skip == 0,
            "Select an offline copy outside linked folders and cloud placeholders."
        );
        ensure!(
            if entry == path {
                metadata.is_file()
            } else {
                metadata.is_dir()
            },
            "Choose a regular JSON file."
        );
        guards.push(file);
    }
    Ok(guards)
}

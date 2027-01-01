<p align="center"><img src="docs/images/banner.svg" width="100%" alt="Rusty Az Utilities: Review Azure resource inventories and resource IDs"></p>
<h1 align="center"><img src="docs/images/icon.svg" width="40" height="40" align="middle" alt=""> Rusty Az Utilities</h1>
<p align="center">
  <a href="https://github.com/rusty-win-tools/AzUtilities/actions/workflows/windows.yml"><img src="https://github.com/rusty-win-tools/AzUtilities/actions/workflows/windows.yml/badge.svg?branch=main" alt="Windows CI and release"></a>
  <a href="https://github.com/rusty-win-tools/AzUtilities/actions/workflows/security.yml"><img src="https://github.com/rusty-win-tools/AzUtilities/actions/workflows/security.yml/badge.svg?branch=main" alt="Repository security"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-blue" alt="MIT license"></a>
</p>
<p align="center"><a href="#windows-downloads">Install</a> &middot; <a href="#review-an-inventory">Review an inventory</a> &middot; <a href="#keyboard-shortcuts">Shortcuts</a> &middot; <a href="#privacy-and-limits">Privacy</a> &middot; <a href="#build-from-source">Build</a> &middot; <a href="https://github.com/rusty-win-tools/AzUtilities/blob/main/docs/images/icon.ico?raw=true">Windows icon</a></p>

Open an Azure inventory on Windows, find untagged resources, compare counts by region and inspect nested resource IDs. No cloud sign-in or Azure SDK is needed to work with a saved file. A separate query builder prepares a read-only Azure CLI command; the app never runs it.

## Windows downloads

Choose the download that matches **Settings > System > About > System type**. No GitHub account is required.

| Your PC | Installer | Portable |
| --- | --- | --- |
| Intel or AMD (x64) | [Install x64](https://github.com/rusty-win-tools/AzUtilities/releases/latest/download/AzUtilities-windows-x64.msi) | [x64 ZIP](https://github.com/rusty-win-tools/AzUtilities/releases/latest/download/AzUtilities-windows-x64.zip) |
| Windows on Arm (ARM64) | [Install ARM64](https://github.com/rusty-win-tools/AzUtilities/releases/latest/download/AzUtilities-windows-arm64.msi) | [ARM64 ZIP](https://github.com/rusty-win-tools/AzUtilities/releases/latest/download/AzUtilities-windows-arm64.zip) |

- **Installer:** Close the app before updating. Run the MSI, then open **Rusty Az Utilities** from Start. It installs for your account only. Uninstall in **Settings > Apps** without removing your data or portable copies.
- **Portable:** Extract the **entire ZIP** into a new folder and run `AzUtilities.exe`. Keep `rusty-azutilities-engine.exe`, the runtime, resources and subfolders together.

Both formats contain the WinUI 3 app, its local Rust engine, .NET and the Windows App SDK.
`AzUtilities.exe` alone is not a portable copy. To check the download in PowerShell, run
`Get-FileHash .\AzUtilities-windows-x64.msi -Algorithm SHA256`, replacing the filename with your MSI or ZIP.
Compare the hash with the entry in [SHA256SUMS.txt](https://github.com/rusty-win-tools/AzUtilities/releases/latest/download/SHA256SUMS.txt) from the same release.

Use Windows 10 or 11 with an OpenGL-capable graphics driver. No administrator privileges are needed.

## Review an inventory

1. Choose **Open JSON**, drop one file onto the window or pass the file path to `AzUtilities.exe` when starting the app. Use a UTF-8 JSON array from `az resource list`, a Resource Graph response containing a `data` array, or an ARM list response containing a `value` array.
2. Search by name, type, location, resource group, ID or `key=value`. The search is a case-insensitive substring match. **Untagged only** finds resources without tags in the export. Missing tags in the file do not prove the resource has no tags in Azure.
3. Choose **Breakdown** to compare counts and percentages by type, region, resource group name or subscription. These counts reflect the current filters. Equal group names across subscriptions are combined. Choose a row to see those resources, then **Clear group** to remove that filter.
4. Select a resource to view its metadata. Hover over a shortened value to see the full text, or use the adjacent copy button. **Inspect resource ID** opens the path in a separate view.
5. **Export matches** saves the filtered resources, including their tags, as a new JSON array. Choose a new name. Existing files are never replaced. The export is a selection, not an Azure deployment template or a complete backup.

This example can be saved as `example.json` to try the viewer offline:

```json
[
  {
    "id": "/subscriptions/00000000-0000-0000-0000-000000000001/resourceGroups/Example/providers/Microsoft.Web/sites/sample/slots/test",
    "location": "eastus",
    "tags": { "Stage": "Test" }
  }
]
```

## Resource IDs and queries

**Resource ID** works even without a file. Paste a full ARM ID starting with `/subscriptions/` or `/providers/`. Copy the parsed parts or use **Inspect parent** to walk up a nested path. This checks the structure, not whether the resource exists or you have access. Portal URLs, query parameters, fragments and IDs over 2,048 bytes are not supported.

To make a fresh export, choose **Use subscription in query** or enter a subscription GUID under **Export query**. Review the page size (1 to 1,000), copy the command and run it yourself in a terminal with [Azure CLI and the Resource Graph extension](https://learn.microsoft.com/azure/governance/resource-graph/first-query-azurecli). This optional step needs a signed-in account with read access. In PowerShell 7, append ` | Set-Content -Encoding utf8 -LiteralPath .\inventory.json` using a **new** filename.

The command retrieves one page. **Partial export** indicates a next link, continuation token, truncation flag or larger reported total. The app never fetches other pages. A bare array has no paging information. Verify scope, permissions and pagination before treating a file as complete.

## Keyboard shortcuts

| Shortcut | Action |
| --- | --- |
| Ctrl+O | Open a JSON file |
| Ctrl+F / Esc | Focus inventory search / clear focused search |
| Ctrl+S | Export matches from Inventory or Breakdown |
| Ctrl+B | Toggle the sidebar |

## Privacy and limits

Parsing, grouping and filtering work offline. No credentials, cloud API calls or telemetry. The app keeps inventory, filters, pasted IDs and command text in memory. The single-instance lock and appearance preferences live under `%LOCALAPPDATA%\Rusty\AzUtilities.WinUI`. Windows clipboard history, folders you sync and commands you run separately have their own privacy settings. Resource IDs and tags can contain sensitive information.

Files are limited to 16 MiB and 25,000 resources. Each row needs a valid string `id`; `location` and `tags` are optional. Tags must be a map of at most 50 nonempty names to string values (up to 2,048 UTF-8 bytes per field). Duplicate resource IDs, invalid rows and malformed JSON reject the import without replacing the open snapshot. The app derives type, name and scope from the ID, keeps location and tags, and ignores other properties.

## App updates

**App updates > Check for updates** compares this copy with the latest stable release on GitHub.
Turn on **Check automatically** for daily checks while the app is open and an in-app notice for each new version.
Checks are optional and off by default. They request only this app's public release address, never upload
your files or install anything. Check preferences and results are saved locally.

## Worksets and offline guide

Open **Worksets** from the sidebar or press **Ctrl+Alt+J**. Search page names,
saved worksets and the built-in guide. Press Enter to open the first matching page.
Choose **Build**, add pages in the order you use them, rearrange the steps and
save a named workset. Reopen it under **Saved** and choose a step to go there.
Press **Ctrl+Alt+J** again to pick up at the next step. A step changes the view;
it never automatically runs a command. Up to 24 worksets are stored locally in
`worksets.txt` alongside appearance settings.

To reuse inputs, drop them into the app first. **Attach last drop** adds up to
64 local paths to a draft. Saving records the paths in plain text, not the files
or unsaved changes. Review the list and use **Open inputs in this view** to send
it through the normal drop handler. Existing format and item limits still apply.
Removing a workset never removes source files.

## WinUI 3 and local builds

The Windows downloads use WinUI 3 and a local Rust engine. Settings and
Worksets live in `%LOCALAPPDATA%\Rusty\AzUtilities.WinUI`, separate from the classic app.

For a framework-dependent build, use the .NET 10 SDK, Windows App Runtime 2, stable Rust
for MSVC, Visual C++ tools and the Windows SDK:

```powershell
dotnet build .\winui\RustyAzUtilities.csproj -c Release -r win-x64 -p:Platform=x64
cargo test --locked --release --manifest-path .\winui\engine\Cargo.toml
```

Open `AzUtilities.exe` in the build output. Keep `rusty-azutilities-engine.exe` and
the other output files beside it. Press **Ctrl+Alt+J** for Worksets and help.

For a self-contained build, run `.\release.ps1` from the repository root.
It checks the Rust engine, publishes the WinUI project and verifies the ZIP
under `dist`. The root Cargo project also contains the classic interface.
GitHub Actions builds x64 and ARM64, checks the installers against the ZIPs,
and publishes both formats and checksums only for the PR merge at the tip of `main`.

## Build from source

Use stable Rust for Windows MSVC with rustfmt and Clippy, Visual Studio C++ Build Tools, the Windows SDK with `rc.exe` and PowerShell 7. Install the target toolchain and C++ libraries for a cross-build.

```powershell
cargo test --locked
cargo clippy --locked --all-targets -- -D warnings
.\release.ps1 -Architecture x64
```

The tests use synthetic JSON and temporary files. The release script runs native tests or cross-compiles them for the other architecture, checks formatting and lints, and puts the portable archive in `dist`.

### Build the Windows installer

From the repository root in PowerShell 7.3 or later, with the .NET 10 SDK:

```powershell
.\release.ps1 -Architecture x64
.\installer\build.ps1 -Architecture x64
```

Use `arm64` in both commands for Windows on Arm. The installer script restores WiX 5.0.2
in a temporary folder and checks every installed file against the ZIP before writing
the MSI to `dist`.

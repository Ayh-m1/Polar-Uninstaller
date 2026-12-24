# Build and CI

## Requirements

- Windows x64
- [Node.js](https://nodejs.org/) 20 or newer
- Rust stable with the MSVC toolchain (`rustup default stable-msvc`)
- NSIS (the Tauri CLI can also download NSIS automatically when it is missing)

## Build Polar Uninstaller v1.2.2

Run these commands from the repository root:

```powershell
npm ci
npm run tauri build -- --bundles nsis
```

Build outputs:

- Standalone portable executable: `src-tauri/target/release/PolarUninstaller.exe`
- Per-machine Setup: `src-tauri/target/release/bundle/nsis/Polar Uninstaller_<version>_x64-setup.exe`

The release version is kept in sync in `package.json`, `src-tauri/Cargo.toml`, and `src-tauri/tauri.conf.json`. Release notes live in `src-tauri/assets/ReleaseNotes.json`.

## Continuous integration

The `Build` workflow in `.github/workflows/Build.yml` runs on pushes to `main`, `v*` tags, pull requests, and manual dispatches. It installs the frontend dependencies, verifies that all version files match (and that a `v*` tag matches the version), builds the standalone EXE and NSIS Setup, then runs `scripts/Test-PublishedBuild.ps1` to verify the artifacts and generate `SHA256SUMS.txt`. The installable and portable files, application license, and privacy policy are uploaded in the `PolarUninstaller-windows-x64` artifact. GitHub Releases are published separately.

## Legacy WPF edition

The older C# / WPF source for v1.1.3 and earlier is kept in `Polar-Uninstaller-WPF/` for reference only. It is not the current release. Building it requires the .NET 9 SDK and PowerShell.

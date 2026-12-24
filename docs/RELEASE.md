# NEXORA — Release, Update & Uninstall (WPF)

## Build locally

```powershell
cd D:\NEXORA-WORKSPACE

# 1. Rust core (release) -> wpf/core/target/release/nexora_core.dll
cd wpf\core; cargo build --release; cd ..\..

# 2. FFmpeg shared DLLs (one-time; gitignored) -> wpf/Nexora.App/ffbin/
#    Download a shared LGPL win64 build (BtbN/FFmpeg-Builds) and copy these 4 files:
#      avcodec-63.dll  avformat-63.dll  avutil-61.dll  swresample-7.dll
#    Without them the app still builds, but YouTube playback falls back to a less reliable
#    temp-file + Media Foundation decoder.

# 3. Publish the WPF app as a self-contained single file
dotnet publish wpf\Nexora.App\Nexora.App.csproj -c Release -r win-x64 `
  --self-contained true -p:PublishSingleFile=true `
  -p:EnableCompressionInSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:IncludeAllContentForSelfExtract=true -o wpf\publish\win-x64
#   -> wpf\publish\win-x64\Nexora.exe  (embeds nexora_core.dll + ffbin\*.dll; ~126 MB, no .NET needed)

# 4. Installer (requires Inno Setup 6)
& "${env:ProgramFiles(x86)}\Inno Setup 6\ISCC.exe" wpf\installer\nexora.iss
#   -> wpf\installer\Output\Nexora-Setup-<version>.exe
```

The installer version + name come from `wpf/installer/nexora.iss` (`MyAppVersion`). Keep it in sync
with the release tag.

## Release via GitHub Actions

`.github/workflows/release.yml` runs on any `v*` tag push: it builds the core (with `cargo test`),
publishes the app, installs Inno Setup, builds the installer, then creates a **GitHub Release**
marked as latest with two assets:

- `Nexora-Setup-<version>.exe` (installer)
- `Nexora.exe` (portable self-contained)

> **FFmpeg in CI:** the workflows do **not** currently fetch the FFmpeg shared DLLs, so a CI-built
> release falls back to the Media Foundation decoder. To bundle the reliable ffmpeg engine, add a
> step before publish that downloads a shared LGPL build and copies the four DLLs into
> `wpf/Nexora.App/ffbin/` (e.g. via `curl`/`Expand-Archive` from a GitHub release asset).

Publish a release:

```powershell
git tag -a v1.0.0 -m "NEXORA 1.0.0 (WPF)"
git push origin v1.0.0     # triggers the Release workflow
```

`.github/workflows/wpf.yml` is the normal CI (build + artifacts) on `main`/PRs touching `wpf/**`.

## Install / uninstall

The installer is per-user (no admin). It installs to **`%LOCALAPPDATA%\NEXORA\`**
(`nexora.exe` + `uninstall.exe`), creates a Start-Menu shortcut, an optional desktop shortcut, and —
when autostart is enabled — an **HKCU Run** entry pointing at the installed `nexora.exe`.

```powershell
# silent install
& ".\Nexora-Setup-1.0.0.exe" /VERYSILENT /NORESTART
# silent uninstall
& "$env:LOCALAPPDATA\NEXORA\uninstall.exe" /VERYSILENT /NORESTART
```

## Data location (kept across reinstall / uninstall)

- SQLite DB + caches: **`%LOCALAPPDATA%\NexoraWpf\`** (`nexora.db`, clipboard image cache).
- Uninstall leaves this folder in place so a reinstall keeps settings/data. To purge, delete the
  folder or use **Settings → Clear all data**.

## Auto-update

**Not enabled.** It would require a code-signing certificate and a hosted update feed. The app does
not fake an updater. Manual update = download the new installer and run it over the old install.

## Rollback

A previously installed `nexora.exe` can be kept as `nexora.exe.old` next to the install so a bad
update can be reverted by renaming it back.

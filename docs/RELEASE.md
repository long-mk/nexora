# NEXORA — Release, Update & Uninstall (Phase 8)

## Build the installer

```powershell
cd D:\NEXORA-WORKSPACE
pnpm install
# IMPORTANT: cargo/tauri do NOT re-embed the frontend dist when only the UI changed.
# Touch a Rust file first so the release binary bundles the current UI:
(Get-Item src-tauri\src\lib.rs).LastWriteTime = Get-Date
pnpm tauri build
```
Outputs (verified present):
- `src-tauri/target/release/bundle/nsis/NEXORA_0.1.0_x64-setup.exe`  (NSIS, per-user)
- `src-tauri/target/release/bundle/msi/NEXORA_0.1.0_x64_en-US.msi`   (MSI, per-machine)

Release profile (`src-tauri/Cargo.toml`): `lto = true`, `codegen-units = 1`, `opt-level = "s"`,
`strip = true`, `panic = "abort"` — size-optimised, symbols stripped.

## Install / uninstall (tested)

NSIS (per-user, no admin):
```powershell
# silent install
.\NEXORA_0.1.0_x64-setup.exe /S
# verify install (per-user): files + Start-Menu shortcut + HKCU Run (only if autostart enabled)
#   install dir: %LOCALAPPDATA%\com.nexora.app  (or the chosen per-user location)
#   uninstaller: <install>\uninstall.exe
# silent uninstall
& "<install>\uninstall.exe" /S
```
MSI:
```powershell
msiexec /i NEXORA_0.1.0_x64_en-US.msi /qn
msiexec /x NEXORA_0.1.0_x64_en-US.msi /qn
```
Uninstall removes program files + shortcuts; user data lives under
`%APPDATA%\com.nexora.app` (SQLite `nexora.db`, clipboard/screenshots cache) and is left in place
so a reinstall keeps settings. To purge data, delete that folder (or use Settings → Clear data).

## Auto-update — status: NOT ENABLED (honest)

Tauri ships an updater (`tauri-plugin-updater`), but it is **intentionally not wired into this
build** because real auto-update requires release infrastructure that does not exist yet:

1. **Signing keypair** — generate once and keep the private key secret:
   ```powershell
   pnpm tauri signer generate -w %USERPROFILE%\.nexora_updater.key
   ```
2. **Config** — put the public key + your update feed in `src-tauri/tauri.conf.json`:
   ```jsonc
   "plugins": {
     "updater": {
       "pubkey": "<the .pub key contents>",
       "endpoints": ["https://YOUR-HOST/nexora/latest.json"]
     }
   }
   ```
3. **Publish** — sign each release (`tauri build` with `TAURI_SIGNING_PRIVATE_KEY`), upload the
   installer + `.sig`, and host a `latest.json` manifest (version, notes, platform→url+signature).
4. Add `tauri-plugin-updater` to `Cargo.toml` + a `check_for_updates` command + capability.

Until steps 1–3 are done by the maintainer, enabling the plugin would only produce a broken
"update check", so it is **documented, not faked**. Manual update = download the newer installer
and run it over the old one.

## Migrations

`persistence::migrate` is idempotent (`CREATE TABLE IF NOT EXISTS`) and stamps `schema_version`
(currently 6). New tables are added per phase; a future `migrate_giai_doan_N`-style versioned
runner can be layered on `schema_version` if an in-place column change is ever needed. Existing
user DBs upgrade simply by opening (no destructive migration).

## Pre-release checklist (see docs/THIRD_PARTY_NOTICES.md)
- [x] cargo test green (33 tests), svelte-check 0/0, tauri build produces NSIS + MSI.
- [x] No GPL code compiled in; only permissive crates.
- [x] Privacy: no clipboard/notification/screenshot content logged; local-first storage.
- [x] Generate bundled `THIRD-PARTY-LICENSES.html` via cargo-about (in `bundle.resources`, verified installed).
- [ ] Set `productName`/`version`/identifier + icons for the release channel.
- [ ] Test on clean Windows 10 and 11 VMs (install → run → uninstall → verify no leftovers).

## Regenerating license notices

The bundled `src-tauri/THIRD-PARTY-LICENSES.html` has two parts:
1. **Rust crates** — `cd src-tauri && cargo about generate about.hbs -o THIRD-PARTY-LICENSES.html`
   (`about.toml` lists accepted SPDX licenses; add new ids there if a dependency introduces one).
2. **npm packages** — `pnpm licenses list --json` (runtime + dev), merged as a second section
   before `</body>`. pnpm gives license ids + metadata (full texts are in `node_modules/<pkg>/LICENSE`).

Then rebuild: touch a Rust file (so the new resource is embedded) and `pnpm tauri build`.

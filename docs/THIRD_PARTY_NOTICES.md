# NEXORA — Third-Party Notices (WPF)

Records every third-party component that ships in or is linked by the NEXORA product, with license
and notice obligations. Maintained alongside `OPEN_SOURCE_AUDIT.md`.

## Shipped runtime dependencies

### .NET / Windows (UI)

| Component | License | Used for |
|---|---|---|
| .NET 8 runtime (`Microsoft.NETCore.App`) | MIT | App host / BCL |
| Windows Desktop (`Microsoft.WindowsDesktop.App`: WPF + WinForms) | MIT | UI (pill + dashboard), system tray |
| Windows App SDK projection (`Microsoft.Windows.SDK.NET` / CsWinRT) | MIT | WinRT interop |
| `Windows.Media.Control` (SMTC) | OS API (via projection above) | Now-playing from other apps |
| Segoe UI / Segoe MDL2 Assets | Microsoft system fonts (not redistributed) | UI text + icons |

### Rust core (`wpf/core`, `nexora_core.dll`) — versions from `wpf/core/Cargo.toml`

| Crate | Version | License | Used for |
|---|---|---|---|
| sysinfo | 0.33 | MIT | CPU / RAM / disk / uptime metrics |
| serde | 1 | MIT OR Apache-2.0 | JSON (de)serialization |
| serde_json | 1 | MIT OR Apache-2.0 | JSON payloads over the C ABI |
| rusqlite | 0.32 (feature `bundled`) | MIT | SQLite persistence |
| SQLite3 (bundled via rusqlite) | — | Public domain | Embedded database engine |
| windows | 0.57 | MIT OR Apache-2.0 | Win32 power API (battery), shell known-folder (FOLDERID_Screenshots), file system, globalization |

The core is built with the `release` profile (`lto = thin`, `opt-level = "s"`, `strip = true`).

## Obligations

- MIT / Apache-2.0 components require retaining copyright + license notices in distributions.
- Bundled SQLite is public domain (no obligation).
- Segoe fonts are provided by the OS and are **not** redistributed with the installer.

## Reference-only repositories — NOT bundled, NOT linked

Used for architecture/UX research only. **No source is copied into the build and no GPL code is
linked or shipped.** Commit hashes, licenses and reuse classification are in `OPEN_SOURCE_AUDIT.md`.

| Project | License | Status |
|---|---|---|
| NabyScape | MIT | research only |
| Aeri / ytm-rs | GPL-3.0 | research only — **not** linked (GPL would be incompatible if bundled) |
| Feishin | GPL-3.0 | research only — **not** linked |

> Guardrail: because ytm-rs and Feishin are GPL-3.0, they must never be vendored/linked into the
> shipped binaries. Only ideas/patterns were consulted.

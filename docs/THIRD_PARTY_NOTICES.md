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
| `Windows.Media.Control` (SMTC) | OS API (via projection above) | Now-playing + media keys |
| Segoe UI / Segoe MDL2 Assets | Microsoft system fonts (not redistributed) | UI text + icons |

### .NET NuGet packages (WPF app)

| Package | Version | License | Used for |
|---|---|---|---|
| NAudio | 2.2.1 | MIT | WASAPI output + sample-provider chain (EQ / normalize / volume / tap) |
| FFmpeg.AutoGen | 9.0.1 | MIT | P/Invoke bindings to the FFmpeg libraries (in-process decoder) |
| Microsoft-WindowsAPICodePack-Shell | 1.1.5 | MIT | Audio file tags + album art via the Windows Shell property system |
| Microsoft.Web.WebView2 | 1.0.2592.51 | Microsoft (redistributable) | Google sign-in for YouTube Music (login only) |

### FFmpeg shared libraries (bundled, loaded at runtime)

The in-process decoder loads **shared** FFmpeg DLLs (`avcodec`, `avformat`, `avutil`, `swresample`)
from `wpf/Nexora.App/ffbin/`, embedded into the single-file exe and self-extracted next to the app.

| Component | License | Notes |
|---|---|---|
| FFmpeg (LGPL build, e.g. BtbN `*-lgpl-shared`) | **LGPL-2.1-or-later / LGPL-3.0** | Used **dynamically linked** (loaded as separate DLLs), **not** statically merged |

Because FFmpeg is used as **separate, dynamically-loaded DLLs** (LGPL "work that uses the library"),
users can **replace the DLLs** in the install folder, satisfying the LGPL's relinkability requirement.
The build is the **LGPL** variant specifically so no **GPL** codec (x264/x265, etc.) is included.
The full LGPL license text must accompany the distribution.

> **Never** the GPL FFmpeg build, and never the GPL reference repos below — the product ships no GPL code.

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
- **FFmpeg (LGPL)**: distributed as separate, dynamically-loaded DLLs so users can replace/relink
  them; the LGPL license text is included with the distribution; the **LGPL** build is used so no GPL
  codec is present.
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

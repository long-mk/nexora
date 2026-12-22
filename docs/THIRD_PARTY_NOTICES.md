# NEXORA — Third-Party Notices

Frozen at Phase 8 (v0.1.0). Exact versions resolved from `src-tauri/Cargo.lock` and the pnpm
lockfile. Maintained alongside `OPEN_SOURCE_AUDIT.md`. Records every third-party component
that ships in or is linked by the NEXORA product, with license and notice obligations.

## Shipped runtime dependencies — Rust backend (`src-tauri`)

| Crate | Version | License | Notice obligation | Used for |
|---|---|---|---|---|
| tauri | 2.13.1 | MIT OR Apache-2.0 | keep notices | App shell / windows / tray |
| tauri-plugin-single-instance | 2.5.5 | MIT OR Apache-2.0 | keep notices | Prevent duplicate launch |
| tauri-plugin-global-shortcut | 2.4.1 | MIT OR Apache-2.0 | keep notices | Rebindable hotkeys |
| tauri-plugin-autostart | 2.7.0 | MIT OR Apache-2.0 | keep notices | Startup toggle |
| tauri-plugin-opener | 2.7.3 | MIT OR Apache-2.0 | keep notices | Open paths/URLs safely |
| tauri-plugin-dialog | 2.9.0 | MIT OR Apache-2.0 | keep notices | Folder/file picker (Music, Screen Tools) |
| serde | 1.0.230 | MIT OR Apache-2.0 | keep notices | Serialization |
| serde_json | 1.0.157 | MIT OR Apache-2.0 | keep notices | JSON payloads |
| rusqlite (bundled) | 0.32.1 | MIT | keep notices | SQLite persistence (public-domain SQLite embedded) |
| sysinfo | 0.33.1 | MIT | keep notices | CPU/RAM/disk/network metrics |
| windows (Win32/Shell) | 0.57.0 | MIT OR Apache-2.0 | keep notices | Power API (battery) + WASAPI (volume) + Shell known-folder (FOLDERID_Screenshots) + Recycle Bin |
| image | 0.25.10 | MIT OR Apache-2.0 | keep notices | PNG encode + thumbnail decode (Screen Tools) |
| arboard | 3.7.0 | MIT OR Apache-2.0 | keep notices | Clipboard text/image read-write |
| base64 | 0.22.1 | MIT OR Apache-2.0 | keep notices | Encode image RGBA for UI |
| rodio | 0.22.2 | MIT | keep notices | Local audio playback |
| cpal | 0.17.3 | Apache-2.0 OR MIT | keep notices | Audio output + device enumeration |
| symphonia | 0.5.5 | **MPL-2.0** | keep notices; file-level copyleft — used **unmodified** as a library | MP3/FLAC/… decoding |
| lofty | 0.22.4 | MIT | keep notices | Audio tags + duration + cover art |
| souvlaki | 0.8.3 | MIT | keep notices | Windows SMTC now-playing + media keys |

> Transitive `windows` 0.44.0 and 0.62.2 also appear in the lock (pulled by Tauri stack / other
> deps); NEXORA's own code targets 0.57.0. All `windows-*` are MIT OR Apache-2.0.
> `bundled` SQLite embeds public-domain SQLite — no copyleft.

## Shipped runtime dependencies — Frontend (`src`)

| Package | Version | License | Used for |
|---|---|---|---|
| svelte | 5.61.1 | MIT | UI framework (runes) |
| @sveltejs/vite-plugin-svelte | 5.1.1 | MIT | Svelte bundling |
| svelte-check | 4.8.1 | MIT | Typecheck |
| vite | 6.4.6 | MIT | Bundler / dev server |
| typescript | 5.9.3 | Apache-2.0 | Type system |
| @tauri-apps/api | 2.13.0 | MIT OR Apache-2.0 | Frontend↔backend bridge |
| @tauri-apps/cli | 2.13.1 | MIT OR Apache-2.0 | Build tooling (dev only) |
| @tauri-apps/plugin-global-shortcut | 2.4.1 | MIT OR Apache-2.0 | Shortcut events |
| @tauri-apps/plugin-opener | 2.7.3 | MIT OR Apache-2.0 | Open paths/URLs |
| @tauri-apps/plugin-autostart | 2.7.0 | MIT OR Apache-2.0 | Startup toggle |
| @tauri-apps/plugin-dialog | 2.9.0 | MIT OR Apache-2.0 | Folder/file picker |

## Build tooling (not shipped in the product)
- Rust toolchain (rustc/cargo) — MIT OR Apache-2.0.
- Inno Setup / NSIS / WiX Toolset — used by `tauri build` to produce installers; their licenses
  apply to the tooling, not the app binary. NSIS is free; WiX is MIT; see `docs/RELEASE.md`.

## Fonts / assets
- **No third-party font or icon asset is shipped.** The UI uses the system font stack
  (`system-ui, "Segoe UI", …`). If the Manrope OFL font (seen in the nabyscape reference) is ever
  adopted, include `OFL.txt` + the Reserved Font Name notice.

## Reference-only (NOT shipped — provenance record)
These repositories were studied for architecture/UX. **No source code from them is copied into the
NEXORA build.** Retain this section for legal traceability.

| Repo | Version / commit | License | Status |
|---|---|---|---|
| NabyScape (BillyNabil/nabyscape) | 2.27.0 | MIT | REFERENCE_ONLY (patterns only; C#/WPF not portable to Tauri) |
| Aeri / ytm-rs (grapedjuice/ytm-rs) | 0.4.2 | GPL-3.0-only | REFERENCE_ONLY — **no code copied** |
| Feishin (jeffvli/feishin) | 1.17.0 @ `6945af69` | GPL-3.0 | REFERENCE_ONLY — **no code copied** |

## Obligations checklist (Phase 8)
- [x] Freeze exact crate/package versions from `Cargo.lock` + lockfile (this file).
- [x] Confirm no GPL-3.0 code (ytm-rs, feishin) is compiled into the product — verified: NEXORA
      uses only permissive crates + its own code; the reference repos were never imported.
- [x] No OFL font or third-party icon bundled (system font stack only).
- [x] No OCR engine is bundled or linked: Windows WinRT OCR and the `tesseract.js` WASM runtime
      (+ `public/ocr` assets, CSP `wasm-unsafe-eval`/`worker-src`) were **removed** — Screen Tools
      is mirror-only. Nothing OCR-related ships.
- [x] Privacy review: no clipboard/notification/screenshot **content** is ever logged (only error
      diagnostics); all data is local-first in the app SQLite DB.
- [x] Full per-dependency license texts bundled in the installer: generated with **cargo-about
      0.9.3** (`src-tauri/about.toml` + `about.hbs`) into `src-tauri/THIRD-PARTY-LICENSES.html`
      (Rust crates + an npm section merged into one file, ~959 KB) and shipped via `bundle.resources`.
      Verified present in the installed app folder and removed on uninstall. Regenerate after any
      dependency change:
      ```powershell
      cargo about generate about.hbs -o THIRD-PARTY-LICENSES.html
      ```
      Note: cargo-about covers **Rust** crates only. The **npm** side is now merged into the same
      `THIRD-PARTY-LICENSES.html` via `pnpm licenses list --json` — a second section lists runtime
      packages (linked into the bundle: `@tauri-apps/api`, plugins) and build-time/dev tools (svelte,
      vite, typescript, …) with license id + homepage. pnpm reports identifiers, not full text; full
      texts live in `node_modules/<pkg>/LICENSE`. Regenerate both, then rebuild:
      ```powershell
      cd src-tauri
      cargo about generate about.hbs -o "$env:TEMP\rust_licenses.html"
      # merge an npm section (from `pnpm licenses list --json`) before </body>, write to
      # src-tauri/THIRD-PARTY-LICENSES.html, then: pnpm tauri build
      ```

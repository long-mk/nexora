# NEXORA — Open-Source Audit (Phase 0)

Version 1.0 | Scope: reference repositories under `NEXORA-REFERENCES/` + planned dependency crates.
Originally written for the **Tauri v2 + Rust + Svelte 5** target.

> **Note (v1.0.0):** NEXORA has since migrated its UI to **WPF (.NET 8) + the same Rust core**
> (`wpf/core` → `nexora_core.dll`). This audit remains valid as the **provenance record** for the
> reference repositories: they were studied for architecture/UX only and are **not bundled or linked**,
> so the GPL-3.0 projects (Aeri/ytm-rs, Feishin) never enter the shipped binaries under either stack.
> Current shipped dependencies are listed in `THIRD_PARTY_NOTICES.md`.

> Purpose: record provenance, licenses, dependencies, architecture and reuse decisions for every
> reference candidate **before** any code is copied. This is a research audit, not an approval to
> redistribute third-party source.

## Classification legend

- `REFERENCE_ONLY` — study architecture/UX; do **not** copy source into the product.
- `REUSE_APPROVED` — reuse code/dependency after license + security + compatibility review.
- `REIMPLEMENT` — rebuild the behavior in NEXORA's own stack (ideas/patterns are not copyrightable).
- `REJECTED` — unsuitable due to license, security, maintenance or compatibility.

## Legal safe path (summary)

Take **architecture and UX patterns** from all three reference apps. Take **actual code** only from
permissive Rust crates (`souvlaki`, `tray-icon`, `global-hotkey`, `keyring`, `rusqlite`, `windows`,
`reqwest`, `tokio`) and from MIT-licensed nabyscape snippets (with attribution). **Never copy
ytm-rs or feishin source** into a distributed build — both are GPL-3.0 copyleft.

---

## 1. nabyscape-main

### Identity & provenance
- **Project:** NabyScape — "Dynamic Island" style desktop companion for Windows.
- **Version:** `2.27.0` (`src/NabyScape/NabyScape.csproj:13`; README confirms "Current release: 2.27.0"). No `.git` (zip download).
- **Origin:** `https://github.com/BillyNabil/nabyscape` (csproj `:19` `RepositoryUrl`).
- **Target framework:** `net10.0-windows10.0.19041.0`, `UseWPF=true`, `UseWindowsForms=true` (csproj `:4-6`).

### License
- **MIT** — `LICENSE:1-3` "MIT License / Copyright (c) 2026 BillyNabil"; csproj `:18` `PackageLicenseExpression=MIT`.
- Bundled third-party notices in `licenses/`: .NET runtime (MIT), Lucide icons (ISC), Fluent System Icons, NAudio (MIT), System.Speech (MIT), and **Manrope font under SIL OFL** (`MANROPE-OFL.txt`) — the only non-permissive asset (font file only).

### Key dependencies (NuGet)
| Package | Version | License |
|---|---|---|
| System.Management | 10.0.0 | MIT (.NET) |
| System.Speech | 10.0.13 | MIT (.NET) |
| NAudio | 2.2.1 | MIT |
| Lucene.Net.Analysis.Kuromoji | 4.8.0-beta00018 | Apache-2.0 |
| NTextCat | 0.3.65 | Apache-2.0 |

### Architecture & relevant components
- **Dynamic Island window:** `src/NabyScape/UI/Island/OverlayWindow.cs` — WPF `Window` set frameless/transparent/topmost: `WindowStyle=None; ResizeMode=NoResize; AllowsTransparency=true; Background=Transparent; ShowInTaskbar=false; Topmost=true; ShowActivated=false` (`:50-51`). ~27 files under `UI/Island/` (IdleDock, AutoTuck, DisplayFollow, DockEditing, NotificationOverlay, PeekCarousel…).
- **Expand/collapse animation & geometry:** `src/NabyScape/Motion/` — `IslandGeometry.cs`, `IslandAmbient.cs`, `Motion.cs`, `ControlFeedback.cs`, `FramePerformance.cs`. States: closed / hover / open.
- **Windows media session (consumer / now-playing reader):** `src/NabyScape/Application/Services.cs` — `GlobalSystemMediaTransportControlsSessionManager.RequestAsync()` (`:119`), subscribes `SessionsChanged`/`CurrentSessionChanged` (`:121`), reads `TryGetMediaPropertiesAsync()` + `GetPlaybackInfo()` + thumbnail stream (`:180-199`).
- **Media UI:** `Features/Media/MediaControls.cs`, `MediaFooterOverlay.cs`, `MediaAppIdentity.cs`, `AudioMixer.cs`, `AmbientAudio.cs`.
- **Lyrics:** `Features/Media/LyricsProviders.cs`, `LyricsService.cs`, `LyricsRomaji(Worker).cs`, `TimedLyricsDocument.cs`. Sources: LRCLIB, BiniLyrics, BetterLyrics, LyricsPlus.
- **Global hotkeys:** `Features/Interaction/EnhancedInteraction.cs:52` — P/Invoke `user32!RegisterHotKey`.
- **Tray:** `Application/App.cs:16,141` — WinForms `NotifyIcon`.
- **Autostart:** `Application/Installer.cs:109` — writes `HKCU\Software\Microsoft\Windows\CurrentVersion\Run`.
- **Native interop:** `Application/Native.cs` — tray-window class detection, `DarkTitleBar`.

### Windows APIs
WinRT SMTC **consumer** (`GlobalSystemMediaTransportControlsSessionManager`), WinForms `NotifyIcon`, `user32!RegisterHotKey`, `HKCU\...\Run`, WPF DPI awareness, WinRT `Windows.Storage.Streams` for artwork.

### Compatibility & risk
- **Stack mismatch:** C#/.NET 10/WPF → cannot drop into Tauri/Rust/Svelte. Value is **architecture/UX patterns only**.
- **License permissive (MIT):** patterns and even snippets are legally reusable with attribution. Caution: do not ship the Manrope TTF without respecting OFL.
- **Security watch-items:** bundles a Python ASR server script (`tools/local_voice_server.py`); romaji runs a spawned short-lived process; AI/voice providers configured by user; API keys in Windows Credential Manager. No remote code download beyond explicit user-triggered installs.
- **Maintenance:** active (v2.27.0). No commit date (no `.git`).

---

## 2. ytm-rs-main (Aeri)

### Identity & provenance
- **Project:** "Aeri" (formerly ytm-rs) — native Rust YouTube Music client (egui + rodio, no Electron).
- **Version:** `0.4.2` (`Cargo.toml:3`). No `.git` (zip).
- **Origin:** `https://github.com/grapedjuice/ytm-rs` (`Cargo.toml:6`). Website aerimusic.app.

### License
- **GPL-3.0-only** — full GPLv3 text (674 lines); `Cargo.toml:5` `license="GPL-3.0-only"`.
- **Vendored crates (`vendor/`, patched via `[patch.crates-io]` Cargo.toml:182-185):**
  | Crate | Version | License | Upstream |
  |---|---|---|---|
  | `vendor/epaint` | 0.37.0 | MIT OR Apache-2.0 | emilk/egui |
  | `vendor/souvlaki` | 0.8.3 | MIT | Sinono3/souvlaki |
  | `vendor/winit` | 0.30.13 | Apache-2.0 | rust-windowing/winit |
  - Each carries ytm-rs-specific patches (RTL/emoji in epaint; MPRIS live updates + Windows seek-handler detach fix in souvlaki; X11/Windows scale+repaint in winit). Those **patches are GPL-authored by ytm-rs** → use upstream crates instead, do not copy patched forks.

### Key dependencies (all permissive)
- **UI/windowing:** eframe/egui/egui_extras 0.37, tao 0.37.1, wry 0.57, wgpu 30.0.1 (opt-in).
- **Audio:** rodio 0.23, symphonia 0.5.5, rubato 5.1, rusty-opus, rusty_mp3, cpal 0.18.2, openh264 0.8 (BSD).
- **Media session:** souvlaki 0.8.3 (MIT).
- **System:** tray-icon 0.26.1, global-hotkey 0.9, keyring 3.6.3, directories 6, raw-window-handle 0.6.
- **Net/data:** reqwest 0.12, tokio 1.53, rusqlite 0.44 (bundled), serde, lofty 0.25.5 / mp4ameta, rquickjs 0.14, ort 2.0.0-rc.15.
- **Windows target (Cargo.toml:101-106):** `windows 0.62.2` with `Win32_Media_Audio`, `Win32_System_Registry`, `Win32_UI_HiDpi`, `Win32_UI_Shell`, `Win32_UI_WindowsAndMessaging`, `UI_Notifications`, `Data_Xml_Dom`, `Win32_Graphics_Dwm`.

### Architecture & relevant components
- **OS media session (provider side):** `src/media.rs` + `vendor/souvlaki/src/platform/windows/mod.rs` wraps `SystemMediaTransportControls` + `ISystemMediaTransportControlsInterop` — **publishes** Aeri's own playback (vs nabyscape which **reads** others). Patched so `detach` removes the seek handler (#884).
- **Autostart:** `src/autostart.rs` — Windows writes `HKCU\…\CurrentVersion\Run` (`:7`); `FLAG="--autostart"`, `Start` enum Off/Window/Minimized/Tray.
- **Global hotkeys:** `src/hotkeys.rs:11-12` — `global_hotkey::{GlobalHotKeyManager, GlobalHotKeyEvent, HotKeyState}`.
- **Tray:** `src/tray.rs:18-19` — `tray_icon::{TrayIcon, TrayIconBuilder}` + menu (song + play/pause/next/prev).
- **Lyrics:** `src/lyrics.rs` — LRCLib (`lrclib.net/api/search` `:33`), TTML/Apple-style, BiniLyrics, Legato; `src/lyrics_cache.rs`.
- **Streaming/playback:** `src/stream.rs`, `src/audio.rs` (+ `audio/{eq,reverb,tempo,limiter,spectrum}`), `src/hls/`, `src/ytm.rs`/`innertube.rs`, `src/ytdlp.rs`/`node.rs`, `src/downloads/`.
- **UI (egui):** `src/ui/` — `mini/`, `lyrics`/`karaoke`, `queue`, `nowplaying`, `settings`, `titlebar`, `palette`, `shell`. `main.rs:172-199` uses `eframe::ViewportBuilder` `with_transparent(true)`/`with_taskbar(false)`.
- **Extras:** `recognize/` (Shazam-style), `sing/` (ONNX vocal removal), `airplay/`/`chromecast.rs`, `transfer/spotify.rs`, scrobble, `keyring`-backed `login.rs`/`vault.rs`.

### Windows APIs
SMTC **provider** via `windows` crate + `ISystemMediaTransportControlsInterop`; `HKCU\...\Run` autostart; global hotkeys via `global-hotkey`; tray via `tray-icon`; HiDpi/DWM/Shell/WindowsAndMessaging; Windows Credential Manager via `keyring`.

### Compatibility & risk
- **GPL-3.0-only copyleft** → any copied code triggers GPL on the combined distributed work. **REFERENCE_ONLY**; reimplement ideas in original Rust.
- **Stack is close to NEXORA** (Rust + `rusqlite` bundled SQLite + `tray-icon` + `global-hotkey` + `keyring` + `windows` + `reqwest`/`tokio`) — but UI is **egui immediate-mode, not Tauri/Svelte**. The system-integration **crates themselves** (MIT/Apache) can be used directly in NEXORA without touching ytm-rs GPL code.
- **Security watch-items:** downloads Node.js + yt-dlp on demand; runs ONNX runtime downloaded at runtime; handles Google/Spotify credentials; network scans for AirPlay/Chromecast. Opt-in but attack-surface — do not inherit blindly.
- **Maintenance:** active (v0.4.2, edition 2024, extensive CI, SECURITY.md, PRIVACY.md).

---

## 3. feishin

### Identity & provenance
- **Project:** Feishin — self-hosted (Subsonic/Navidrome/Jellyfin) music player, Electron + React.
- **Exact commit:** `6945af695f2eaa81b4d483ff3810f94f3ad21503` — **2026-12-10 02:38:53 +0000** — `fix(player): sanitize MPRIS track IDs so the D-Bus connection isn't dropped (#2737)`.
- **Latest tag:** `v1.17.0-73-g6945af69` → **73 commits after `v1.17.0`**, branch `development`.
- **package.json version:** `1.17.0`; **license field:** `GPL-3.0` (`:16`).
- **Origin:** `https://github.com/jeffvli/feishin`.

### License
- **GPL-3.0** — full GPLv3 text (674 lines). No dual-license. No vendored subfolder licenses (uses npm deps).

### Key dependencies (npm, permissive)
- **Shell:** electron ^43.8.7, electron-vite ^5.0.0, electron-builder ^26.18.0, electron-store ^8.2.0, electron-updater ^6.8.11, electron-localshortcut ^3.2.1, electron-log ^5.4.4.
- **UI:** react ^19.3.1, typescript ^5.9.3, @mantine/core ^9.7.5, @radix-ui/react-context-menu, zustand ^5.1.0, @tanstack/react-query 5.96.2, motion ^12, react-router ^7, react-window, cmdk.
- **Audio/lyrics/metadata:** node-mpv (fork), mpris-service ^2.1.2, music-metadata ^11, taglib-wasm ^2.4.1, kuroshiro, wavesurfer.js, audiomotion-analyzer/butterchurn, @xhayper/discord-rpc.

### Architecture & relevant components
- **Process model (electron-vite):** `src/main` (main), `src/preload` (IPC bridge `window.api`), `src/renderer` (React UI), plus `src/remote`, `src/web`. See `docs/agents/architecture.md`.
- **Main-process features:** `src/main/features/core/` — `player/` (`index.ts`, `media-keys.ts`), `lyrics/` (`lrclib.ts`, `genius.ts`, `netease.ts`, `simpmusic.ts`, `furigana.ts`), `dlna/`, `discord-rpc/`, `visualizer/`, `settings/`, `tag-editor/`, `remote/`, `custom-themes/`, `autodiscover/`. Platform dirs: `features/win32/index.ts` (**empty stub `export {}`**), `features/linux/mpris.ts`, `features/darwin/dock-menu.ts`.
- **Renderer UX (key reference for NEXORA library UX):** `src/renderer/features/` — `albums`, `artists`, `songs`, `playlists`, `favorites`, `genres`, `folders`, `queue`, `now-playing`, `lyrics`, `radio`, `similar-songs`, `search`, `sidebar`, `titlebar`, `window-controls`, `player`, `settings`, `sharing`, `context-menu`, `visualizer`, `analytics`, `login`, `servers`.
- **Media keys:** `src/main/features/core/player/media-keys.ts:28-36` — Electron `globalShortcut.register('MediaPlayPause'/'MediaStop', …)`.

### Windows APIs
Electron `globalShortcut` (media keys), Electron `Tray` (`src/main/index.ts:21,363,530`), Electron `BrowserWindow` frameless/always-on-top for custom titlebar. **No native SMTC provider and no Windows autostart found** — `features/win32/index.ts` is an empty stub; grep for `setLoginItem`/`openAtLogin`/`autoLaunch`/`autostart` → no matches.

### Compatibility & risk
- **GPL-3.0 copyleft** → **REFERENCE_ONLY**; do not copy React/Electron component code. UX/layout patterns (not copyrightable expression) can be reimplemented in Svelte.
- **Stack mismatch:** Electron/React/TS → NEXORA is Tauri/Rust/Svelte. Component structure (virtualized lists via react-window, Mantine controls, Zustand stores, TanStack Query data layer, lyrics/queue/playlist layouts) is a strong **UX/architecture reference** portable in spirit to Svelte.
- **Security watch-items:** connects to user self-hosted servers; `electron-updater` (remote updates); DLNA/SSDP local network; Discord RPC; spawns `mpv`; stores server credentials via `electron-store`.
- **Maintenance:** very active (commit 2026-12-10, 73 commits past v1.17.0, Dependabot).

---

## Classification matrix

| Repo / component | License | Class | Justification |
|---|---|---|---|
| **nabyscape (whole)** | MIT | **REFERENCE_ONLY** | C#/.NET/WPF; not drop-in for Tauri/Rust/Svelte; MIT so snippets reusable with attribution. |
| nabyscape island window flags + state machine | MIT | REFERENCE_ONLY | Reimplement WPF `Window` flags as Tauri window config. |
| nabyscape SMTC consumer (`Services.cs`) | MIT | REIMPLEMENT | Model for "read now-playing"; rewrite in Rust via `windows` crate. |
| **ytm-rs (whole / app code)** | GPL-3.0-only | **REFERENCE_ONLY** | Copyleft; cannot copy into distributed product. |
| ytm-rs souvlaki/egui/eframe UI code | GPL (app) / MIT-Apache (crates) | REFERENCE_ONLY | egui ≠ Svelte; study SMTC provider flow only. |
| ytm-rs autostart / hotkeys / tray / lyrics logic | GPL-3.0 | REIMPLEMENT | Rewrite in Rust; ideas (Run key, global-hotkey, LRCLib) not protected. |
| Underlying crates (`souvlaki`, `tray-icon`, `global-hotkey`, `keyring`, `rusqlite`, `windows`, `reqwest`, `tokio`) | MIT / Apache-2.0 | **REUSE_APPROVED** | Permissive; add directly to NEXORA independent of ytm-rs GPL code. |
| ytm-rs vendored `epaint`/`winit`/`souvlaki` forks | MIT-Apache / Apache / MIT | REFERENCE_ONLY | Their GPL patches are ytm-rs's; use upstream crates instead. |
| **feishin (whole)** | GPL-3.0 | **REFERENCE_ONLY** | Copyleft; Electron/React ≠ Tauri/Svelte; do not copy. |
| feishin library/playlist/queue/lyrics UX layouts | GPL (expression) | REIMPLEMENT | Rebuild equivalent UX in Svelte; patterns/ideas free. |

## NabyScape → NEXORA mapping (Phase 1 foundation)

| NabyScape concept | NEXORA equivalent (Tauri v2) |
|---|---|
| `OverlayWindow` frameless/transparent/topmost WPF Window | Tauri `WebviewWindow` `decorations:false, transparent:true, always_on_top:true, skip_taskbar:true, shadow:false` |
| closed / hover / open island states + `IslandGeometry` animation | CSS/Svelte-animated pill → expanded panel; state in a Svelte store |
| SMTC consumer (`Services.cs`) | Rust `windows` crate `GlobalSystemMediaTransportControlsSessionManager` → event-bus `music://external-state-changed` (Phase 3) |
| WinForms `NotifyIcon` tray | Tauri `tray-icon` / `tauri::tray` |
| `RegisterHotKey` global hotkeys | `global-hotkey` crate / Tauri global-shortcut plugin |
| `HKCU\...\Run` autostart | `tauri-plugin-autostart` or direct registry write |

## Prioritized reference plan (all modules)

1. **Phase 1 Core/Island** — nabyscape (window flags, state machine, animation, tray, hotkeys, autostart) — REIMPLEMENT.
2. **Phase 2 System/Quick Settings** — Windows APIs; LibreHardwareMonitor (not yet cloned) for sensor feasibility — REIMPLEMENT; honest "unavailable" states.
3. **Phase 3 Music** — ytm-rs + feishin for UX/lyrics/queue/SMTC provider+consumer patterns — REFERENCE_ONLY; use permissive crates (`souvlaki`, `rusqlite`, `symphonia`, `rodio`) — REUSE_APPROVED.
4. **Phase 4 Notifications/Hardware** — Windows `UI_Notifications`; device enumeration via `windows` crate — REIMPLEMENT.
5. **Phase 5 Clipboard/File Shelf** — Windows clipboard formats + safe file ops — REIMPLEMENT.
6. **Phase 6 Productivity/Screen Tools** — Tesseract/Windows OCR (not yet cloned) — REIMPLEMENT.

## Deferred downloads (not needed yet)
- LibreHardwareMonitor (Phase 2/4 feasibility), Tesseract / Windows OCR samples (Phase 6), small timer/task projects (Phase 6). Clone only when the relevant phase approaches; keep sources under `NEXORA-REFERENCES/`, never bundled.

## Open items / not found
- No `.git` on nabyscape / ytm-rs → commit hashes unavailable (version from manifests only). feishin commit captured above.
- feishin has no Windows autostart or native SMTC provider in this snapshot.

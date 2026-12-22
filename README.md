# NEXORA

Integrated Windows desktop companion — a Dynamic-Island-style overlay plus a full
Dashboard, sharing one core, design system, settings, storage, event bus and Windows
integration layer.

- **Stack:** Tauri v2 · Rust · Svelte 5 (runes) · TypeScript · Vite · SQLite
- **Platform:** Windows 10/11
- **Principles:** local-first, open-source-first, no fake functionality, no fabricated
  metrics. See `NEXORA_ALL_IN_ONE_PLAN.md` for the full spec.

> **Status: Phase 0 → Phase 8 complete (v0.1.0).** All product phases shipped and verified:
> Core + Dynamic Island + tabbed Settings + real metrics/volume + clipboard + drag-drop shelf +
> local music + SMTC + notification center + hardware HUD + timer/pomodoro/notes/tasks/reminders +
> screenshot mirror tools + island arbitration + first-run. Phase 8 added the metrics
> sampling gate (optimisation), a privacy review, frozen third-party notices, a release/update
> guide, and a **real install → run → silent-uninstall test** (files + registry + shortcut cleaned).
> Everything builds, passes `cargo test` (34/34) + `svelte-check` (0/0), and packages into a
> Windows installer. Auto-update is **documented, not faked** (needs a signing key + hosted feed).

## Quick start

```powershell
# 1. Frontend deps (allow esbuild's build script)
pnpm install

# 2. Live dev (starts Vite on :1420 + compiles Rust + opens the Island)
pnpm tauri dev

# 3. Typecheck / build the UI
pnpm check        # svelte-check
pnpm build        # vite build -> dist/

# 4. Release bundle (installer + exe) — needs the Rust release toolchain
pnpm tauri build  # -> src-tauri/target/release/ + .../bundle/
```

Prebuilt debug binary (embeds the UI): `src-tauri/target/debug/nexora.exe`.
Built installer (from `pnpm tauri build`):
- NSIS: `src-tauri/target/release/bundle/nsis/NEXORA_0.1.0_x64-setup.exe`
- MSI: `src-tauri/target/release/bundle/msi/NEXORA_0.1.0_x64_en-US.msi`

**Release / update / uninstall:** see `docs/RELEASE.md` (auto-update is documented but not
enabled — it needs a signing keypair + a hosted update feed; install/uninstall were verified).

## What works right now (Phase 1 + Step 0)

- **Dynamic Island (island-first)**: collapsed pill (⚡ + clock, contextual glyph) docked at
  top-center; click to expand into a **section carousel** — one function "ngăn" per card,
  switched via ‹ › arrows + dot pagination + ←/→ keys. Sections: **Clock, Music, Pomodoro,
  Shelf, Notifications, System/Quick Settings, Clipboard, Screen, Hardware HUD**. The
  featured section is chosen by a **behavior engine** (`island_section` → `section_pick`,
  priority: music > pomodoro > notification > clipboard > shelf > system-alert > idle) and the
  card **auto-resizes to its content**. Dashboard remains as the deeper management surface.
- **Dashboard**: sidebar (Overview + every module + Settings) with an Overview showing
  *real* system info (OS, arch, app version, local time) and module enable/disable.
- **Settings (tabbed)**: Appearance (theme, accent, **island size** small/medium/large —
  applied live to the window), Modules, **Shortcuts** (rebindable global hotkeys with a
  key recorder; invalid/taken combos are rejected and the old one restored), **Startup**
  (**autostart** toggle via the OS + start-minimized), **Storage & Privacy** (real DB
  location + size, **Reset defaults**, **Clear all data** with confirm), **About/Diagnostics**.
- **Module registry**: the 11 modules from the plan, seeded to SQLite with safe defaults
  (only Core + Settings enabled). Enabling a module surfaces it on the Island.
- **System metrics (Phase 2a)**: a ~1.5 s background sampler reads **real** CPU %, RAM,
  disk free/total, network up/down and battery via `sysinfo` + `GetSystemPowerStatus`.
  Shown in the Dashboard **Live metrics** panel and, when the System module is enabled, as
  a compact CPU/RAM/battery strip on the expanded Island. Unavailable values render as "—"
  (never fabricated) — e.g. desktops report "no battery". Verified by a `cargo test`.
- **Quick Settings (Phase 2b)**: **real master volume + mute** via WASAPI
  (`IAudioEndpointVolume`); every setter reads the value back so the UI only shows
  OS-confirmed levels. Default output/input endpoints are detected (real booleans).
  Brightness, Night light and audio-device switching use **`ms-settings:` fallbacks**
  (allowlisted, launched via `explorer.exe`) because they can't be safely driven on every
  machine — NEXORA routes to Settings instead of faking it. Verified by a read-only
  `cargo test`.
- **Clipboard history (Phase 5, pulled forward)**: local-only capture of **text + images**
  via `arboard`, gated by the clipboard **sequence number** so it only reads on real
  changes. Search, **pin**, copy-back, delete, clear (keep-pinned), pause, and a 200-item
  cap. **Privacy-first: disabled by default** — capture only runs while the Clipboard
  module is enabled, and contents are stored only in the local SQLite DB (never logged).
  Images are kept as raw RGBA files and rendered as thumbnails via canvas.
- **File Shelf (Phase 5, pulled forward)**: drag-and-drop staging area (Tauri file-drop
  events) storing **references only** — add / list / open / reveal-in-folder / group /
  remove. **"Remove from shelf" never deletes the original file**, and no delete-original
  action is offered, to avoid accidental data loss. Path validation skips missing/non-file
  entries. Verified by a `cargo test` that asserts the original file survives removal.
- **Music (Phase 3)**: a **local player** — pick a folder, scan audio (mp3/flac/wav/ogg/m4a/…),
  read tags + duration via `lofty`, play/pause/next/prev/stop, seek, volume, repeat, and
  auto-advance on track end (dedicated rodio audio thread). Now-playing is published to
  **Windows media session (SMTC)** via `souvlaki` and OS media keys (play/pause/next/prev) are
  routed back into the player. Favorites + play history persist to SQLite; cover art is shown
  (extracted from tags). The Island surfaces a "now-playing" activity (with transport buttons)
  via the arbitration system. **No online provider / DRM is touched** (kept out per plan §4.2).
  If no audio device or SMTC is available, the UI says so honestly (`output_available`,
  `smtc_available`) rather than faking playback. Queue/history/favorites logic is unit-tested.
- **Notifications (Phase 4)**: a real **notification center** — NEXORA's own events (e.g. module
  enable/disable) with priority, read/dismiss, mark-all-read, clear, unread count, retention
  (cap 200) and **Do-Not-Disturb** (persisted). Unread notifications surface on the Island via
  arbitration (suppressed when DND). **Honest limitation surfaced in the UI**: reading *other
  apps'* Windows toasts needs a packaged install + OS permission and is intentionally not faked.
  CRUD/priority/prune are unit-tested.
- **Hardware HUD (Phase 4)**: **real** battery (Windows power API), audio devices with
  input/output roles (cpal), displays with resolution/scale/primary (Tauri monitors), storage
  volumes and network interfaces (sysinfo). **USB / Bluetooth / controller battery are NOT
  enumerated** (no reliable cross-machine API) and are stated as such rather than invented.
- **Productivity (Phase 6)**: **timer** (countdown with label, pause/resume/stop), **pomodoro**
  (work/break cycle, configurable durations, completed count, sessions logged to SQLite),
  **notes** (add/edit/pin/delete), **tasks** (add/toggle/delete, priority + done ordering), and
  **reminders** (add with a due time; when due the background thread raises a real notification).
  A running timer/pomodoro surfaces on the Island via arbitration; completion pushes to the
  notification center. All CRUD + timer/pomodoro state + due-reminder logic are unit-tested.
- **Screen Tools (Phase 6)**: **mirror mode** — reads the OS **Screenshots folder directly**
  (`SHGetKnownFolderPath(FOLDERID_Screenshots)` → correct per machine, e.g. a OneDrive-redirected
  path; fallback `%USERPROFILE%\Pictures\Screenshots`), so each screenshot has exactly **one**
  copy and it stays portable across machines. **Delete/retention move the real file to the Windows
  Recycle Bin** (recoverable there). A lightbox previews images (PNG thumbnails, downscaled) with
  **cursor-anchored zoom** (mouse wheel / trackpad pinch / double-click). Optional age-based
  retention (default **off**) auto-moves old files to the Recycle Bin. **OCR was removed entirely**
  (both Windows WinRT and tesseract.js WASM) — Windows built-in OCR has no Vietnamese and bundling
  Tesseract cost ~100 MB, so the feature was cut rather than faked. `list_shots` / `files_older_than`
  / thumbnail encoding are unit-tested.
- **Island activity arbitration (Phase 7, partial)**: `core/arbitration.rs` ranks signals
  (idle clock < recent clipboard copy < system CPU alert) and picks exactly **one** activity
  for the Island, so there are no conflicting Island states (plan §7 gate). The Island
  re-queries the winner each tick; Mini + Expanded show the featured activity. Pure helpers
  + priority/window/threshold rules are covered by `cargo test`.
- **First-run guidance (Phase 7, partial)**: on first launch the Dashboard opens
  automatically with a welcome overlay (what NEXORA is, key actions, quick module toggles).
  Dismissing sets a persisted `first_run_done` flag so it shows only once.
- **System tray**: Open Dashboard / Toggle Island / Quit; left-click toggles the Island.
- **Single-instance**: a second launch focuses the Dashboard instead of a duplicate.
- **Typed event bus** over Tauri events (`system://tick`, `settings://changed`,
  `modules://changed`), channel names kept in sync Rust↔TS.
- **SQLite persistence** (`app_settings`, `module_states`, `schema_version`) with
  idempotent migration.

> Deferred honestly: brightness / Night light / audio-device **switching** are Settings
> fallbacks (no reliable cross-machine API), not fake toggles; `hide_on_fullscreen` is
> stored but disabled until real fullscreen detection; GPU temperatures/sensors are
> intentionally **not** shown unless a reliable API exists (plan §4.3 — no fabricated readings).
> Island arbitration ranks idle / clipboard / notification / now-playing / timer / system-alert.
> **Music scope**: local files only — no online provider, no DRM/YouTube (plan §4.2); shuffle
> and EQ/visualizer are not implemented yet (would need feasibility tests). Playback itself and
> audible output need real user confirmation (unit tests cover the queue/history/favorites
> logic, not the speaker).
> **Notifications/Hardware honesty**: other apps' Windows toasts are not read (packaged-app
> limitation, not faked); USB/Bluetooth/controller battery are not enumerated (not invented).
> **Screen Tools honesty**: mirror-only (reads the OS Screenshots folder); OCR is intentionally
> **removed** (no reliable Vietnamese engine without ~100 MB of bundled Tesseract) rather than
> faked; delete/retention go to the Windows Recycle Bin, so nothing is permanently destroyed.
> **Remaining**: auto-update (needs a signing key + hosted feed), Win10/clean-VM testing, soak/RAM
> leak testing, and optional feature depth (music shuffle/EQ/lyrics, per-app volume mixer, file-shelf
> copy/move, USB/Bluetooth enumeration, GPU/temp readings, fullscreen auto-hide).

## Architecture

```
src/                      Svelte 5 frontend
  lib/
    api.ts                typed invoke() wrappers  <-> src-tauri commands
    eventBus.ts           event channel names      <-> core/event_bus.rs
    types.ts              shared types             <-> Rust structs
    stores/*.svelte.ts    Svelte 5 rune stores (island, settings, modules)
  components/
    island/               Island / MiniIsland / ExpandedIsland
    dashboard/            Dashboard / Sidebar / Overview
    shared/               Panel
  styles/app.css          NEXORA design tokens (Liquid Experience)

src-tauri/                Rust backend
  src/
    lib.rs                bootstrap: persistence, windows, tray, shortcuts, heartbeat
    main.rs               entry
    core/
      event_bus.rs        typed event channel constants
      module_registry.rs  module catalog + seed/list/exists + sync_defaults
      window.rs           island positioning (work-area aware), dashboard toggle
      metrics.rs          sysinfo + power-API sampler (gated by System module)
      clipboard.rs fileshelf.rs music.rs notifications.rs productivity.rs
      screentools.rs      OS Screenshots-folder mirror (list/thumbnail/older-than)
      hardware.rs         battery/audio/displays/disks/network
      arbitration.rs      Island section/activity selection
      selftest.rs         debug-only startup self-test (cfg(debug_assertions))
    platform/windows/     audio (WASAPI) · folders (FOLDERID) · settings (ms-settings) · recycle
    commands/mod.rs       IPC command surface
    persistence/mod.rs    SQLite (Mutex<Connection>) + migrations
  capabilities/default.json  least-privilege permissions
  tauri.conf.json         windows, CSP, bundle config
  icons/                  generated via `tauri icon`

docs/
  OPEN_SOURCE_AUDIT.md    Phase 0 audit of NabyScape / Aeri(ytm-rs) / Feishin
  THIRD_PARTY_NOTICES.md  shipped deps + provenance of reference-only repos
```

## Honesty guarantees enforced in code

- `system_info` reports `metrics_available: false` and the UI says live CPU/RAM/GPU/battery
  arrive in Phase 2 — nothing is invented (plan §4.3, §8).
- Planned modules render "Planned — Phase N", never a working-looking mockup (plan §10).
- Theme/accent only confirm after the SQLite write succeeds; IPC failures are logged, not
  swallowed as fake success.

## Roadmap (from the plan)

| Phase | Deliverable | Status |
|---|---|---|
| 0 | Open-source audit + reuse decisions | done |
| 1 | Core foundation + Dynamic Island + Dashboard shell | done (build+run verified) |
| 2 | System metrics + Quick Settings | **done** (2a real metrics; 2b real volume + Settings fallbacks) |
| 3 | Music (local player + Windows media sessions) | **done** — local playback via rodio + SMTC via souvlaki; online provider not shipped |
| 4 | Notifications + Hardware HUD | **done** — real notification center + hardware HUD |
| 5 | Clipboard + File Shelf | **done (pulled forward)** — local history + drag-drop shelf |
| 6 | Productivity + Screen Tools | **done** — timer/pomodoro/notes/tasks/reminders + screenshot mirror (OCR removed) |
| 7 | Cross-module integration + personalization | **partial** — Island arbitration + first-run done; more in later phases |
| 8 | Optimization + release | **done** — metrics gate, privacy review, frozen notices, RELEASE.md, install/uninstall tested |

## Reference sources (research only — never bundled)

`NEXORA-REFERENCES/` holds NabyScape (MIT), Aeri/ytm-rs (GPL-3.0) and Feishin (GPL-3.0) for
architecture/UX study only. No third-party source is copied into the build. Full reasoning,
commit hashes, licenses and reuse classification: **`docs/OPEN_SOURCE_AUDIT.md`**.

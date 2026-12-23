# NEXORA — ALL-IN-ONE DEVELOPMENT & OPEN-SOURCE MASTER PLAN
Version 2.1 | Windows 10/11 | WPF (.NET 8, C#) + Rust core (cdylib, `nexora_core.dll`) + SQLite

> **Architecture note:** NEXORA was originally planned around Tauri v2 + Svelte. The shipped product
> is now **WPF (.NET 8) for the UI + a Rust cdylib core** exposed over a C ABI (P/Invoke), with SQLite
> persistence. This plan is kept as the product/architecture spec updated to the WPF stack; the Tauri
> implementation lives only in git history (tag `v0.1.0`).


## 1. Product definition
NEXORA is one integrated Windows desktop companion, not a music app. It combines a compact Dynamic Island-style interface, contextual panels and a full Dashboard. All modules share one Core, design system, settings, storage, event bus and Windows integration layer.

Product principles:
- Local-first; no mandatory server or paid AI API.
- Open-source-first, but reuse only after license/security/compatibility review.
- Common actions should work from the Island or compact panels.
- Dashboard is for deeper management, not the only way to use NEXORA.
- No fake functionality, fabricated metrics or false success states.
- One coherent, user-friendly product—not separate apps embedded in one window.

## 2. UX structure
### Mini Island
Small pill-shaped window near the top center. Shows the most relevant activity: music, timer, notification, system status, clipboard or hardware. Keep it compact and avoid excessive controls.

### Expanded Island
Context-aware expansion for music controls, timer actions, notification previews, system metrics, clipboard items, screenshot/OCR previews and device status.

### Compact Panels
Focused popovers for Quick Settings, Notification Center, Clipboard, File Shelf, Music Queue/Lyrics and Productivity tools. They should close predictably and support keyboard focus.

### Dashboard
Sidebar: Overview, Music, System, Notifications, Quick Settings, Clipboard, File Shelf, Productivity, Screen Tools, Hardware HUD, Settings.

## 3. Design and usability
Visual direction: NEXORA Liquid Experience—restrained glass surfaces, smooth short animations, readable typography and a distinct NEXORA identity. Apple/macOS and Dynamic Island are inspiration only; do not copy branding or assets.

Suggested dark tokens:
- Background `#101114`; secondary `#191B20`; Island `#050506`; card `#202127`
- Primary text `#F5F5F7`; secondary text `#92949E`; accent `#8B7CFF`
- Blue `#579BFF`; success `#45D483`; warning `#FFB547`; danger `#FF5F67`

Support light/dark themes, accent color, transparency, blur, Island size/position, corner radius and reduced motion.

Usability rules:
- Clear icons; labels for unfamiliar actions; tooltips for icon-only controls.
- Readable text, adequate hit targets, consistent color meanings.
- Good defaults and first-run guidance.
- Plain-language errors with recovery steps.
- Confirm destructive actions.
- Distinguish removing an item from NEXORA from deleting the original file.
- Keyboard navigation and configurable shortcuts.
- Do not enable every module or startup task by default.

## 4. Modules and feature scope

### 4.1 Nexora Core
App lifecycle, module manager, Island and panel host, Dashboard shell, window manager, transparent/frameless/topmost behavior, multi-monitor/DPI, smart placement, fullscreen handling, tray, global hotkeys, startup/background lifecycle, typed event bus, shared theme/settings, diagnostics and module failure isolation.

### 4.2 Nexora Music
Two distinct modes:
- Local player: NEXORA plays local files; playback, seek, queue, playlists, metadata, artwork, favorites and history.
- External media controller: read/control Windows media sessions where apps expose metadata and commands.
Additional candidates: synced lyrics, EQ, bass/treble, normalization and visualizer—only after real technical feasibility tests.
YouTube Music is experimental, not a release promise. Do not bypass DRM, paywalls or access controls.

### 4.3 Nexora System
CPU, RAM, GPU, disk, network, battery, power state, uptime and process overview where reliable APIs exist. Never invent temperatures or sensor readings. Show unavailable metrics honestly and avoid wasteful polling.

### 4.4 Nexora Notifications
Show supported Windows/app notifications, DND, priority, timeout, history where permitted, clear actions and source details. Do not promise access to every app or complete notification history. Provide retention/privacy settings.

### 4.5 Nexora Quick Settings
Volume, audio input/output, brightness, Wi-Fi, Bluetooth, airplane mode, night light, dark mode, battery saver, power mode and privacy shortcuts where Windows APIs permit. If a setting cannot safely be controlled, open the appropriate Windows Settings page. Never claim success without OS confirmation.

### 4.6 Nexora Clipboard
Local clipboard history for text, images and paths; search, pin, categorize, copy again, delete, retention and pause capture. Local-only by default. Never log clipboard contents.

### 4.7 Nexora File Shelf
Temporary staging area for dragged-in files; group, reorder, preview, open, copy, move, rename and archive. Clearly distinguish Remove from Shelf from deleting the original file. Use safe path and archive handling.

### 4.8 Nexora Productivity
Clock/world clock, timer, alarm, stopwatch, Pomodoro, notes, tasks, reminders, calendar view where supported, calculator and optional habit tracking. Define offline vs external integration behavior.

### 4.9 Nexora Screen Tools
Do not rebuild screenshot capture initially; Windows already provides Win+Shift+S/Snipping Tool. Focus on receiving screenshots from clipboard, paste/import, recent image shelf, preview, OCR Vietnamese/English, copy/search OCR text, save/delete and automatic cleanup. Provide paste/import fallback if clipboard pickup is unreliable.

### 4.10 Nexora Hardware HUD
Connected Bluetooth/USB devices, audio devices, microphone/camera status, headset/keyboard/mouse battery and controller status where exposed. Never invent battery percentages or device identity.

### 4.11 Nexora Settings
General, Appearance, Dynamic Island, Modules, Notifications, Shortcuts, Storage, Privacy, Startup, About/Diagnostics. Include reset defaults and clear data-retention controls.

## 5. Open-source research strategy across the whole app

Every candidate must be classified:
- `REFERENCE_ONLY`: study architecture/UX; do not copy source.
- `REUSE_APPROVED`: reuse only after license, security and compatibility review.
- `REIMPLEMENT`: implement the behavior in NEXORA's stack.
- `REJECTED`: unsuitable due to license, security, maintenance or compatibility.

Initial reference map:

| Area | Candidate/reference | What to study |
|---|---|---|
| Core, Island, Windows media | NabyScape | Island states, windows, animation, media sessions, Windows integration |
| Music online | Aeri / ytm-rs | YouTube Music provider, queue, lyrics, stream architecture |
| Music library UX | Feishin | Library, albums, artists, playlist, queue, lyrics |
| Audio playback | Rodio, Symphonia | Rust playback/decoding feasibility |
| System/hardware | LibreHardwareMonitor and Windows APIs | Sensor coverage, device telemetry and integration |
| Screen Tools | Tesseract and Windows OCR | OCR accuracy, packaging and language support |
| Clipboard/File Shelf | Windows APIs and clipboard/file-manager projects | Clipboard formats, safe file operations and UX |
| Productivity | Small timer/task projects | Scheduling and interaction patterns |

This is a research shortlist, not approval to ship or copy each project. Verify exact repository, version, commit, license, dependency licenses, maintenance and security.

Important:
- NabyScape uses C#/.NET/WPF — the same UI stack as NEXORA — so its Core/Island/Windows patterns are directly applicable; still study and port specific logic or reimplement rather than copy wholesale.
- ytm-rs/Aeri and Feishin publish GPL-3.0 licensing. Do not copy their code into a distributed product until GPL obligations and distribution model have been reviewed.
- MIT still requires preserving notices. Assets, fonts, icons and dependencies may have separate licenses.
- Maintain `OPEN_SOURCE_AUDIT.md` and `THIRD_PARTY_NOTICES.md`, recording URL, commit, license, dependencies, reused files, modifications and obligations.

## 6. Workspace structure
Keep references separate from the product repository:

```text
NEXORA-WORKSPACE/
├── NEXORA/                    # Main application
├── NEXORA-REFERENCES/         # Research only; never bundled
│   ├── nabyscape/
│   ├── ytm-rs/
│   ├── feishin/
│   └── other-references/
└── planning/
    ├── NEXORA_MASTER_SPEC.md
    ├── NEXORA_ALL_IN_ONE_PLAN.md
    ├── OPEN_SOURCE_AUDIT.md
    └── THIRD_PARTY_NOTICES.md
```

Suggested source organization (matches the current repo):
```text
wpf/
  Nexora.App/                WPF UI (C#/.NET 8)
    IslandWindow.*           Dynamic-Island pill
    DashboardWindow.*        Dashboard (sidebar + pages)
    CommandPaletteWindow / WelcomeWindow / ShotViewerWindow
    ModuleManager / MemoryTrim / CoreNative / Settings / Theme / Autostart
    ClipboardMonitor / MusicMonitor / MusicPlayer / ProdScheduler /
      ReminderScheduler / NotifyWatcher / ScreenToolsService / VolumeService / HotkeyManager
  core/src/                  Rust cdylib (the native core)
    lib.rs                   C ABI: nexora_init / nexora_call (JSON RPC)
    db.rs                    SQLite persistence + module catalog + ops
  installer/nexora.iss       Inno Setup installer
```

## 7. Architecture
Layers:
1. Presentation: WPF windows/views (XAML + C#), the pill's section carousel and the Dashboard.
2. Application Core: use cases, module manager, event bus and command orchestration.
3. Domain Modules: module-specific business logic.
4. Platform Integration: Windows APIs, media sessions, devices, notifications and filesystem.
5. Persistence: SQLite and app-managed cache.

Each module defines stable ID, name/version, init/shutdown, enabled state, capabilities, default settings, commands/events, UI entry points, diagnostics and tests.

Use typed/versioned events such as:
- `music://playback-state-changed`
- `system://metrics-updated`
- `notifications://received`
- `clipboard://item-added`
- `productivity://timer-updated`
- `hardware://device-changed`

Do not broadcast large binary payloads continuously; use file/cache references.

SQLite candidate tables: `app_settings`, `module_settings`, `module_states`, `music_tracks`, `music_playlists`, `music_history`, `clipboard_items`, `file_shelf_items`, `notes`, `tasks`, `reminders`, `alarms`, `pomodoro_sessions`, `screenshot_items`, `ocr_results`, `notification_history`, `widget_settings`. Add tables incrementally with versioned migrations.

## 8. Security and privacy
- Least-privilege Windows capabilities; validate all core/UI inputs; no unrestricted shell execution.
- Avoid unrestricted shell execution.
- Restrict filesystem access to user-selected paths and app-managed storage.
- Safe path normalization and archive extraction.
- Do not log clipboard content, notification bodies, credentials or tokens.
- Securely store online credentials if an online provider is approved.
- Retention controls for clipboard, screenshots, notifications and caches.
- Confirm destructive operations.
- Isolate module failures from Core.
- Never report a Windows setting changed until confirmed.
- Never fabricate metrics, OCR, playback or device status.

## 9. Roadmap and acceptance gates

### Phase 0 — Existing repo inspection and open-source audit
Inspect NEXORA repository/environment. Clone NabyScape first. Record commit, license, dependencies, architecture, relevant Island/Media/Windows/Motion components, compatibility and risks. Create audit report. Do not copy code yet.
**Gate:** audit and reuse decisions documented.

### Phase 1 — Core Foundation and Dynamic Island
Set up WPF (.NET 8) + the Rust cdylib core, design system, Mini/Expanded Island, Compact Panel, Dashboard shell, window management, tray, hotkeys, settings, module registry, multi-monitor/DPI baseline and lifecycle.
**Gate:** runnable integrated NEXORA shell with tests/build report.

### Phase 2 — System and Quick Settings
Implement reliable metrics and supported controls; add Windows Settings fallbacks.
**Gate:** every metric/action is real or explicitly unavailable.

### Phase 3 — Music
Local playback, library, metadata, queue, playlists, Windows media sessions, lyrics and feasible effects; experimental online provider isolated.
**Gate:** real playback and correct Island synchronization.

### Phase 4 — Notifications and Hardware HUD
Supported notification integration, DND, device enumeration and supported telemetry.
**Gate:** no fabricated notification/device information.

### Phase 5 — Clipboard and File Shelf
Clipboard history/search/pin, file staging, safe file operations and retention.
**Gate:** file safety and retention tests pass.

### Phase 6 — Productivity and Screen Tools
Timers, Pomodoro, notes, tasks, reminders, screenshot clipboard/import workflow and OCR.
**Gate:** real OCR and reliable timer lifecycle.

### Phase 7 — Cross-module integration and personalization
Island activity arbitration, module settings, themes, shortcuts, first-run guidance and cross-module tests.
**Gate:** no conflicting Island states or shortcuts.

### Phase 8 — Optimization and release
Profile release build, test memory/CPU, migrations, privacy/security, Windows 10/11, installer/update/uninstall and documentation.
**Gate:** no critical data-loss, security or stability issues.

Every phase must leave the app buildable and runnable. Do not implement all modules simultaneously.

## 10. AI coding-agent rules
For each task:
1. Inspect the current repository and environment.
2. Read the master spec and current phase plan.
3. Plan only the current phase.
4. Preserve existing work; do not overwrite without explanation.
5. Implement real behavior, not visual-only mockups.
6. Keep the Rust core's C ABI/JSON contract and the C# P/Invoke wrappers aligned.
7. Add/update tests.
8. Run format, lint, typecheck, tests and build as appropriate.
9. Fix failures before claiming completion.
10. Report changed files, commands, results, limitations and next task.

Never bundle research repositories into the installer. Never copy third-party code before license review. Never claim a feature/build/test works without evidence.

## 11. What to download first
You do not need all repositories immediately.

First download/clone NabyScape because it is useful for Core, Island, Windows window behavior and media integration patterns:

```powershell
mkdir NEXORA-REFERENCES
cd NEXORA-REFERENCES
git clone https://github.com/BillyNabil/nabyscape.git
```

Later, when Music is ready for research:
```powershell
git clone https://github.com/grapedjuice/ytm-rs.git
git clone https://github.com/jeffvli/feishin.git
```

If Git is not installed, use GitHub → Code → Download ZIP. Do not install/build every project immediately. Keep sources outside the NEXORA repository. Downloading for inspection does not grant permission to copy or distribute.

As other modules approach, add references selectively: LibreHardwareMonitor for hardware feasibility, Tesseract/Windows OCR for Screen Tools, Windows API examples for Clipboard/Quick Settings, and small timer/task projects for Productivity.

## 12. Phase 0 prompt
> Read `NEXORA_MASTER_SPEC.md` and `NEXORA_ALL_IN_ONE_PLAN.md`. Inspect the existing NEXORA repository and environment first. Inspect NabyScape in `NEXORA-REFERENCES/nabyscape` if present. Only perform repository and open-source audit. Do not implement product features and do not copy source code into NEXORA. Record commit hash, license, dependency licenses, architecture, relevant components, Windows APIs, compatibility with the WPF (.NET) + Rust-core stack, security and maintenance risks. Create `OPEN_SOURCE_AUDIT.md` and a prioritized reference plan for ALL NEXORA modules, not Music alone. Classify each candidate as REFERENCE_ONLY, REUSE_APPROVED, REIMPLEMENT or REJECTED. Never mark reuse approved without evidence. Preserve existing project files.

## 13. Product acceptance checklist
- NEXORA remains one integrated application.
- Island, panels and Dashboard share one consistent state and design system.
- Modules can be enabled/disabled without breaking Core.
- Every shipped feature performs real work.
- Unsupported Windows APIs/devices are communicated honestly.
- Settings and user data persist correctly.
- Destructive operations are safe and explicit.
- Local-first privacy behavior is documented.
- Third-party notices and license obligations are complete.
- Windows 10/11 install, update and uninstall are tested.

**North star:** NEXORA should feel like one coherent desktop experience, not a folder of separate utilities placed inside one window.

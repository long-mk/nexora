# NEXORA

An integrated Windows desktop companion — a **Dynamic-Island-style pill** plus a full
**Dashboard**, sharing one native core, settings, storage and Windows-integration layer.

- **Stack:** WPF (.NET 8, C#) for the UI + a **Rust cdylib core** (`nexora_core.dll`) called
  over a C ABI (P/Invoke) · SQLite (bundled) · Windows 10/11
- **Principles:** local-first, open-source-first, **no fake functionality, no fabricated metrics**.
  Anything that looks interactive really does something; anything the OS can't reliably provide is
  shown as unavailable rather than invented.

> **Status: v1.0.0 — WPF stack.** The project was migrated from its original Tauri/Svelte
> implementation to a native WPF + Rust-core stack (the Tauri version is preserved in git history /
> tag `v0.1.0`). The WPF app builds, passes the Rust core unit tests, and ships as a self-contained
> single-file exe + an Inno Setup installer. See `docs/RELEASE.md`.

## Layout

```
wpf/
  Nexora.App/            WPF UI (C#/.NET 8)
    IslandWindow.*       the Dynamic-Island pill (dock, drag+snap, sections, widgets)
    DashboardWindow.*    the management dashboard (collapsible sidebar + pages)
    CommandPaletteWindow / ShotViewerWindow / WelcomeWindow
    ModuleManager.cs     feature-module switch (stops/starts services, refreshes UI)
    MemoryTrim.cs        returns idle memory to the OS
    Music (YouTube Music client):
      YtmClient.cs         InnerTube API (home/search/suggestions/stream/visitorData)
      MusicPlayer.cs       NAudio/WASAPI playback + queue/EQ/normalize/visualizer/lyrics
      FfmpegNative.cs      in-process FFmpeg decoder (FFmpeg.AutoGen + bundled LGPL DLLs)
      TenBandEqSampleProvider / LoudnessNormalizeSampleProvider / TapSampleProvider
      LrcClient.cs         LRCLib lyrics;  MediaSession.cs  SMTC media keys
      YtmSession.cs / YtmLoginWindow.*   DPAPI-encrypted session + WebView2 Google sign-in
      MusicMonitor.cs      SMTC now-playing from other apps
    ClipboardMonitor / ProdScheduler / ReminderScheduler / NotifyWatcher /
      ScreenToolsService / VolumeService / HotkeyManager / CoreNative / Settings / Theme / Autostart
  core/                  Rust cdylib (the native core)
    src/lib.rs           C ABI: nexora_init / nexora_call (JSON RPC) / free_string
    src/db.rs            SQLite persistence + module catalog + all ops
  installer/nexora.iss   Inno Setup installer definition
docs/                    release, performance, license & audit notes
```

The UI reads **real** values from the Rust core (`sysinfo` + Win32 power/shell APIs) and from the
Windows runtime (WASAPI volume, SMTC media session, FOLDERID known-folders, Recycle Bin).

## Build & run (dev)

```powershell
# 1. Build the Rust core (produces wpf/core/target/release/nexora_core.dll)
cd wpf/core
cargo build --release
cargo test --lib          # core unit tests

# 2. Place the FFmpeg shared DLLs once (see "FFmpeg audio engine" below)
#    -> wpf/Nexora.App/ffbin/  (gitignored, not in the repo)

# 3. Run the WPF app (the csproj copies nexora_core.dll + ffbin\*.dll next to the exe)
cd ..
dotnet run --project Nexora.App -c Debug
```

Requires the **.NET 8 SDK** and a **Rust toolchain** (MSVC). The app is single-instance
(named mutex): a second launch exits quietly so only one pill is on screen.

## FFmpeg audio engine

YouTube Music playback decodes streams **in-process** via
[`FfmpegNative.cs`](wpf/Nexora.App/FfmpegNative.cs) using **FFmpeg.AutoGen** + the shared
FFmpeg libraries. Those DLLs are **~116 MB** and are therefore **gitignored** — a clean clone
must drop them in once, otherwise the app falls back to a less reliable
temp-file + Media Foundation decoder (YouTube playback may stall).

**Where:** `wpf/Nexora.App/ffbin/`

**What (exactly these 4 files):**
- `avcodec-63.dll`
- `avformat-63.dll`
- `avutil-61.dll`
- `swresample-7.dll`

**How to get them:**
1. Download a **shared, LGPL, win64** FFmpeg build — e.g.
   [`BtbN/FFmpeg-Builds`](https://github.com/BtbN/FFmpeg-Builds/releases) →
   `ffmpeg-n<ver>-latest-win64-lgpl-shared-<ver>.zip`.
2. Extract it and copy the four `bin\*.dll` above into `wpf/Nexora.App/ffbin/`.

The pinned build tested against is **FFmpeg 9.1** (libavcodec 63 / libavutil 61 / libswresample 7).
If you use a different major version the sonames change (e.g. `avcodec-62`); `FfmpegNative` probes
`avcodec-63.dll` then `avcodec-62.dll`, so adjust that probe if you pin another version.
The libraries are loaded at runtime from `ffbin/` (via `SetDllDirectory`), and are embedded into the
single-file `Nexora.exe` at publish time (`IncludeAllContentForSelfExtract`), so end users need no
extra files.

## Publish & installer

```powershell
# Self-contained single-file exe (no .NET needed on target).
# Requires ffbin\*.dll present (see above) so the reliable ffmpeg decoder is bundled.
dotnet publish wpf/Nexora.App/Nexora.App.csproj -c Release -r win-x64 `
  --self-contained true -p:PublishSingleFile=true `
  -p:EnableCompressionInSingleFile=true `
  -p:IncludeNativeLibrariesForSelfExtract=true `
  -p:IncludeAllContentForSelfExtract=true -o wpf/publish/win-x64

# Installer (needs Inno Setup): ISCC.exe wpf/installer/nexora.iss
#   -> wpf/installer/Output/Nexora-Setup-1.0.0.exe
```

> **CI note:** `.github/workflows/{wpf,release}.yml` currently do **not** fetch the FFmpeg DLLs,
> so a CI-built release falls back to the Media Foundation decoder. To bundle ffmpeg in CI, add a
> step before publish that downloads a shared LGPL build and copies the four DLLs into
> `wpf/Nexora.App/ffbin/`.

## Feature modules

The pill's sections and the dashboard's pages are driven by a **module registry** stored in the
core. Toggling a module in **Settings → Modules**:

- **starts/stops its background service** (so disabled features stop consuming CPU/RAM), and
- **adds/hides its pill section + dashboard nav item live** — no restart, and
- **keeps its stored data** (disabling never deletes history).

Default enabled: **System, Music, File Shelf** (+ infrastructure Core/Settings). Clock is always on.

| Module | Pill section | What it shows (real data) |
|---|---|---|
| system | System | CPU %, RAM used/total, battery, uptime, disks (hardware merged here) |
| music | Music | **YouTube Music client** — search + home feed + radio, streaming playback, queue, lyrics, EQ, visualizer (see below) |
| clipboard | Clipboard | recent text/image history with per-item copy-back (search in Dashboard) |
| notifications | Notifications | unread count; NEXORA events; optional experimental Windows-toast capture |
| productivity | Productivity | open tasks; timer + pomodoro (Dashboard) |
| screen-tools | Screen | thumbnail grid of the OS Screenshots folder; click opens the Windows viewer |
| file-shelf | Shelf | quick file references; open via Windows "Open with"; **remove never deletes the original** |

## Music — YouTube Music client

The Music page is a **native YouTube Music client** (behaviour modelled on the open-source Aeri
project; no code copied). It talks to YouTube's public **InnerTube** API directly from C#
(`YtmClient.cs`):

- **Home feed** with mood chips + horizontally-scrollable shelves (album / playlist / artist / video
  cards); extra feeds (new releases, charts, explore) are merged so the page is full even for
  lighter accounts. Continuation ("Xem thêm") loads more.
- **Search** with **autocomplete suggestions** (queries + matching songs/artists/albums).
- **Streaming playback** resolved via the VISIONOS player client (plain AAC, no signature/PO-token),
  with **login-gated personalisation** (liked / history) via a one-time Google sign-in.
- **Real queue** (append / reorder / remove), repeat (off / all / one), shuffle, seek, sleep timer,
  next-track prefetch.
- **Lyrics / karaoke**: line-synced from LRCLib with a word-by-word fullscreen karaoke mode.
- **10-band EQ** (RBJ biquads), **loudness normalisation**, and a **spectrum visualizer** — all on the
  decoded PCM.
- **System media keys** via Windows **SMTC** (`MediaSession.cs`).

**Login:** a compact WebView2 window opens Google's sign-in page directly; the resulting session
cookies are stored **DPAPI-encrypted** (per Windows user) and never leave the machine. Signing in is
optional (guest feed works); logout clears the session.

### In-process FFmpeg audio engine

Decoding uses **`FfmpegNative.cs`** — **FFmpeg.AutoGen** driving the bundled **shared FFmpeg DLLs
in-process** (single process, no `ffmpeg.exe` child). A decode thread fills a ring buffer that feeds
the NAudio/WASAPI output chain
(`reader → EQ → normalize → tap(visualizer) → volume → WasapiOut`), so network jitter doesn't glitch
audio and all FFmpeg calls stay on one thread. Seeking is in-place (`av_seek_frame`). The DLLs are
**LGPL** and loaded dynamically from `ffbin/` (see *FFmpeg audio engine* above and
`docs/THIRD_PARTY_NOTICES.md`). If they are ever missing, the app falls back to a temp-file +
Media Foundation decoder.

> WPF's own `MediaPlayer` cannot play HTTP, and NAudio's `MediaFoundationReader` over the stream URL
> is unreliable — hence the dedicated in-process FFmpeg decoder.

## The pill (Dynamic Island)

- Docked to the **top or bottom** edge (horizontal edges only); drag to reposition, snaps to the
  nearest horizontal edge with start/center/end alignment.
- Collapsed → pill with status dot + clock; hover to peek; click to expand.
- Expanded → a section carousel: **‹ ›** buttons switch sections; the wheel **scrolls the body** or,
  over the **header** (or with **Shift**), switches sections; content auto-measured, scrolls when long.
- Graphical widgets: CPU/RAM **gauges**, a music **equalizer**, an **ambient** accent wash that
  breathes, and a status dot that **pulses** when something is active.

## Storage & data

- SQLite DB at **`%LOCALAPPDATA%\NexoraWpf\nexora.db`** (shared by the installed app and dev builds).
- Installed to **`%LOCALAPPDATA%\NEXORA\nexora.exe`** with an autostart entry (HKCU Run key).
- Settings, module states, clipboard, shelf, notifications, tasks/notes/reminders all persist locally.
- **No telemetry to NEXORA servers** (there are none); clipboard / notification capture is local-only.
  The Music feature contacts **YouTube** (`music.youtube.com`, `googlevideo.com`, `ytimg.com`,
  LRCLib) solely to stream music / fetch lyrics / sign in — its own privacy terms apply.

## Honesty guarantees

- Unavailable readings render as "—"/"không có" (e.g. no battery on a desktop), never fabricated.
- File Shelf "remove" deletes only the app's reference, never the original file (verified in the core).
- Screen Tools is a **mirror** of the OS Screenshots folder; delete/retention move files to the
  Windows **Recycle Bin** (recoverable), not permanent deletion.
- Auto-update is **not** enabled (would need a signing key + hosted feed) — not faked.

## Third-party & reference sources

- Shipped runtime dependencies and licenses: **`docs/THIRD_PARTY_NOTICES.md`**.
- `NEXORA-REFERENCES/` (NabyScape, Aeri/ytm-rs, Feishin) are **research-only**; no third-party source
  is copied into the build, and **no GPL code is bundled**. Full reasoning: **`docs/OPEN_SOURCE_AUDIT.md`**.

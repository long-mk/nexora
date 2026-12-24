# NEXORA — Performance notes (WPF)

Measured on the dev machine (Windows 11, 12 cores, 32 GB, 125% DPI). Figures are **observed**, not
aspirational. Re-measure with `Get-Process nexora | Select WorkingSet64,PrivateMemorySize64` or
`scripts/nexora_profile.ps1`.

## Memory

- The app is a self-contained **.NET 8 WPF** process. Its committed/private footprint sits around
  **~200–230 MB** at idle — this is the .NET runtime + WPF + WinForms (tray) + the WinRT media
  projection (SMTC), i.e. the stack baseline, **not a leak** (it does not grow over time).
- Packaging barely matters for RAM: self-contained vs framework-dependent measured within ~30 MB of
  each other (self-contained only changes disk size). The single-file exe is **~126 MB** because it
  embeds the shared **FFmpeg** DLLs (~116 MB) for the in-process decoder; without them it'd be ~76 MB.
- **Audio decode cost is small**: `FfmpegNative` decodes 60 s of audio in ~30–50 ms (≈1400× realtime)
  and adds only **~31 MB** resident while playing (measured); the ffmpeg libraries are loaded lazily
  on first play, so idle RAM is unaffected. A decode thread + ring buffer keeps the WASAPI render
  thread off the network so jitter doesn't glitch audio.
- **Working set is trimmed** so the RAM Task Manager reports stays low when idle:
  `MemoryTrim` runs `SetProcessWorkingSetSize(-1)` (and, after the dashboard closes, an aggressive
  GC + thumbnail-cache clear). Observed idle working set drops from ~290 MB to **~25–45 MB**; after
  opening then closing the Dashboard it returns to ~33 MB. The committed heap (~200 MB) is paged out
  and reclaimed by the OS while idle.

## CPU

- Background work is timer-driven and cheap: pill clock tick 1 s; clipboard poll 900 ms (skips unless
  the clipboard **sequence number** changed); SMTC poll 3 s; reminder due-check 20 s.
- **Disabled modules stop their service entirely** (`ModuleManager`), so a disabled Clipboard/Music/
  Productivity/Notifications feature consumes no polling CPU/RAM.

## UI responsiveness (no UI-thread blocking)

- **Screenshot thumbnails decode off the UI thread** (`Task.Run` + `await`) and pop in progressively;
  the pill opens instantly. Decoded thumbnails are **cached by `path|width`** (bounded, cleared on
  memory trim) so re-navigating doesn't re-decode.
- `ScreenToolsService.List()` only reads file timestamps + sorts — it does **not** open every image
  for metadata. The dashboard grid is capped (≈120) and loads asynchronously.
- **Recycle Bin operations run on a background thread** so deleting a screenshot never freezes the UI.
- The pill's expand/collapse animates size; the transparent window renders in software, so the drop
  shadow blur is kept low and heavy effects are avoided.

## Known cost

- Enabling **Music** loads the Windows Media (SMTC) WinRT projection (~tens of MB). Keep the module
  off if now-playing isn't needed.

## Open items

- Soak/leak testing over long sessions, and a clean-VM / Win10 pass.

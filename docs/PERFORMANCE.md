# NEXORA — Release Build Performance

Real measurements of the **installed release build** (`nexora.exe`, v0.1.0, Tauri release
profile: `lto=true`, `codegen-units=1`). Numbers were captured with Windows process counters —
not estimated. This closes the "profile release build / test memory–CPU" item of **Phase 8**.

## Environment

| Field | Value |
|---|---|
| OS | Windows 11 Home Single Language, build 26300 |
| CPU | 12 logical processors |
| Total RAM | 31.7 GB |
| App | NEXORA 0.1.0 (per-user install, `C:\Users\LONG\AppData\Local\NEXORA\nexora.exe`) |
| Date | 2026-12-21 (Asia/Ho_Chi_Minh, +07:00) |

## Method

- Footprint = **NEXORA process tree**: `nexora.exe` + its full `msedgewebview2.exe` descendant
  cluster (the UI runs inside WebView2, so counting only `nexora.exe` would understate memory).
- **RAM** = sum of `PrivateMemorySize64` (private working set — avoids double-counting shared
  pages) across the tree.
- **CPU** = Δ`TotalProcessorTime` over a 2 s window ÷ window ÷ logical cores × 100 → **% of the
  whole machine** (0–100). Averaged over ~10–13 windows per scenario.
- Driver: `scripts`/`nexora_profile.ps1` (Get-Process based). UI states triggered via the built-in
  global hotkeys (`Ctrl+Alt+I` island, `Ctrl+Alt+D` dashboard) and clipboard churn via `Set-Clipboard`.

## Results

| Scenario | CPU %machine (avg / max) | RAM total (avg / max) MB | `nexora.exe` only |
|---|---|---|---|
| Idle (pill collapsed, no interaction) | **0.28 / 0.39** | **187 / 188** | ~13 MB |
| Island expanded (carousel visible) | **0.39 / 1.04** | **186 / 199** | ~13 MB |
| Clipboard churn (~80 writes / 24 s) | **0.35 / 0.58** | **187 / 199** | ~13 MB |
| Dashboard window open | **4.33 / 8.44** | **299 / 331** | ~15 MB |

### Reading the numbers

- **Idle is very light**: well under 1 % of a 12-core machine and ~190 MB total (≈13 MB is the
  Rust host; the rest is the WebView2 render/GPU/utility processes that every Tauri app carries).
- **Expanding the Island and clipboard activity barely move CPU** — the background modules
  (metrics poller, clipboard watcher, notification listener) are cheap and the clipboard watcher
  polls rather than spins.
- **Opening the Dashboard is the heaviest case** (≈4–8 % CPU, ≈300 MB) because it mounts a second,
  content-rich WebView2 window. It is transient (only while the dashboard is shown).
- `nexora.exe` (the Rust core) stays ~13–15 MB in every scenario — the bulk of memory is WebView2,
  which is inherent to the Tauri architecture, not app bloat.

## Limitations (honest)

- Measured on **one machine, one session per scenario group** (idle / expanded / clipboard share
  one launch; dashboard from a separate launch, whose idle baseline was ~220 MB — so dashboard
  RAM is reported as the absolute measurement, and its delta-over-idle in that session was ≈ +79 MB).
- **Music playback and Pomodoro-running were not profiled** here: no local music library is
  configured on this machine and those states are hard to trigger headlessly. They are expected to
  add a small, bounded cost (audio decode thread / 1 s timer tick).
- WebView2 process count fluctuates with Windows/Edge version; totals above are for the captured
  session.
- **No sustained soak / leak test** was run (e.g. hours-long). Only short (~20–26 s) windows.
- Windows 10 and clean-VM testing remain **open** (separate Phase 8 item).

## Verdict vs Phase 8 gate

Idle and typical Island use are **light and stable** (sub-1 % CPU, ~190 MB). No runaway CPU or
memory growth observed in the sampled windows. Remaining Phase 8 evidence gaps: Windows 10 / VM
matrix, auto-update, and a long-duration leak soak.

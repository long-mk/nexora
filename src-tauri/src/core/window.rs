//! Window management: the frameless/transparent/topmost Island and the Dashboard.
//!
//! Ported from the NabyScape pattern (see docs/OPEN_SOURCE_AUDIT.md) — WPF `Window`
//! flags become Tauri window config + these helpers. The Island can dock to any screen
//! edge; top/bottom render horizontally, left/right vertically.

use tauri::webview::WebviewWindowBuilder;
use tauri::{
    AppHandle, LogicalSize, Manager, PhysicalPosition, PhysicalSize, WebviewUrl, WebviewWindow,
};

const MARGIN: f64 = 12.0;

/// Size (logical px) and place the island against a screen edge, in physical pixels
/// (respects DPI). `edge` = "top" | "bottom" | "left" | "right".
pub fn place_island(island: &WebviewWindow, edge: &str, width: u32, height: u32) {
    let _ = island.set_size(LogicalSize::new(width, height));
    // Use the monitor the window is currently on (multi-monitor aware); fall back to primary.
    let monitor = island
        .current_monitor()
        .ok()
        .flatten()
        .or_else(|| island.primary_monitor().ok().flatten());
    let Some(monitor) = monitor else { return };
    let scale = monitor.scale_factor();
    let m = (MARGIN * scale) as i32;
    let pw = (width as f64 * scale) as i32;
    let ph = (height as f64 * scale) as i32;
    // Use the work area (excludes the Windows taskbar) so a bottom/left/right dock never
    // overlaps the taskbar.
    let wa = monitor.work_area();
    let apos = wa.position;
    let asize = wa.size;
    let aw = asize.width as i32;
    let ah = asize.height as i32;
    let (x, y) = match edge {
        "bottom" => (apos.x + (aw - pw) / 2, apos.y + ah - ph - m),
        "left" => (apos.x + m, apos.y + (ah - ph) / 2),
        "right" => (apos.x + aw - pw - m, apos.y + (ah - ph) / 2),
        _ => (apos.x + (aw - pw) / 2, apos.y + m), // top
    };
    let _ = island.set_position(PhysicalPosition::new(x, y));
}

/// Startup placement (default top-center until the frontend applies the saved edge).
pub fn position_island_top_center(island: &WebviewWindow) {
    let size = island.outer_size().unwrap_or(PhysicalSize::new(168, 48));
    let scale = island.scale_factor().unwrap_or(1.0);
    place_island(island, "top", (size.width as f64 / scale) as u32, (size.height as f64 / scale) as u32);
}

/// Re-anchor the Island to its edge WITHOUT changing its size (fixes a small position drift
/// after another window opens, without the visible "jump" that resizing causes).
pub fn reposition_island(app: &AppHandle, edge: &str) {
    if let Some(island) = app.get_webview_window("island") {
        let scale = island.scale_factor().unwrap_or(1.0);
        let s = island.outer_size().unwrap_or(PhysicalSize::new(168, 48));
        let w = (s.width as f64 / scale) as u32;
        let h = (s.height as f64 / scale) as u32;
        place_island(&island, edge, w, h);
    }
}

/// Show an existing Dashboard, or create it once (single-instance).
pub fn open_dashboard_window(app: &AppHandle) {
    if let Some(existing) = app.get_webview_window("dashboard") {
        let _ = existing.show();
        let _ = existing.set_focus();
        return;
    }

    let builder = WebviewWindowBuilder::new(
        app,
        "dashboard",
        WebviewUrl::App("index.html".into()),
    )
    .title("NEXORA — Dashboard")
    .inner_size(1080.0, 720.0)
    .min_inner_size(900.0, 600.0)
    .resizable(true)
    .decorations(true)
    .always_on_top(false)
    .background_color(tauri::window::Color(16, 17, 20, 255))
    .center();

    if let Err(err) = builder.build() {
        // Never claim success silently — log for diagnostics.
        eprintln!("[NEXORA] failed to open dashboard window: {err}");
    }
}

/// Toggle the Dashboard by hiding/showing (keeps the webview alive → instant, reliable reopen;
/// destroy/recreate could leave a blank window on some GPU/remote setups).
pub fn toggle_dashboard(app: &AppHandle) {
    if let Some(w) = app.get_webview_window("dashboard") {
        if w.is_visible().unwrap_or(false) {
            let _ = w.hide();
        } else {
            let _ = w.show();
            let _ = w.set_focus();
        }
    } else {
        open_dashboard_window(app);
    }
}

/// Show/hide the Island (tray click + Ctrl+Alt+I).
pub fn toggle_island(app: &AppHandle) {
    if let Some(island) = app.get_webview_window("island") {
        if island.is_visible().unwrap_or(false) {
            let _ = island.hide();
        } else {
            let _ = island.show();
            let _ = island.set_focus();
        }
    }
}

/// Resize + reposition the Island for a given edge (logical px).
pub fn resize_island(app: &AppHandle, width: u32, height: u32, edge: &str) {
    if let Some(island) = app.get_webview_window("island") {
        place_island(&island, edge, width, height);
    }
}

/// Snap the island to the screen edge nearest its current position (used after a manual
/// drag). Returns the chosen edge so the caller can persist + reorient.
pub fn snap_island_to_edge(app: &AppHandle) -> Option<String> {
    let island = app.get_webview_window("island")?;
    let monitor = island.primary_monitor().ok().flatten()?;
    let pos = island.outer_position().ok()?;
    let size = island.outer_size().ok()?;
    let wa = monitor.work_area();
    let mpos = wa.position;
    let msize = wa.size;
    let cx = pos.x + size.width as i32 / 2;
    let cy = pos.y + size.height as i32 / 2;
    let left_d = cx - mpos.x;
    let right_d = mpos.x + msize.width as i32 - cx;
    let top_d = cy - mpos.y;
    let bot_d = mpos.y + msize.height as i32 - cy;
    let min = [left_d, right_d, top_d, bot_d].iter().copied().min().unwrap();
    let edge = if min == top_d {
        "top"
    } else if min == bot_d {
        "bottom"
    } else if min == left_d {
        "left"
    } else {
        "right"
    };
    Some(edge.to_string())
}

//! Window management: the frameless/transparent/topmost Island and the Dashboard.
//!
//! Ported from the NabyScape pattern (see docs/OPEN_SOURCE_AUDIT.md) — WPF `Window`
//! flags become Tauri window config + these helpers.

use tauri::webview::WebviewWindowBuilder;
use tauri::{AppHandle, LogicalSize, Manager, PhysicalPosition, PhysicalSize, WebviewUrl, WebviewWindow};

/// Center the Island horizontally near the top edge of the primary monitor, in
/// physical pixels (respects DPI).
pub fn position_island_top_center(island: &WebviewWindow) {
    if let Ok(Some(monitor)) = island.primary_monitor() {
        let msize = monitor.size();
        let mpos = monitor.position();
        let wsize = island
            .outer_size()
            .unwrap_or_else(|_| PhysicalSize::new(420, 180));
        let top_margin = (12.0 * monitor.scale_factor()) as i32;
        let x = mpos.x + (msize.width as i32 - wsize.width as i32) / 2;
        let y = mpos.y + top_margin;
        let _ = island.set_position(PhysicalPosition::new(x, y));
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
    .center();

    if let Err(err) = builder.build() {
        // Never claim success silently — log for diagnostics.
        eprintln!("[NEXORA] failed to open dashboard window: {err}");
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

/// Resize the Island window (logical px) when it expands/collapses.
pub fn resize_island(app: &AppHandle, width: u32, height: u32) {
    if let Some(island) = app.get_webview_window("island") {
        let _ = island.set_size(LogicalSize::new(width, height));
    }
}

//! Dynamic global hotkeys.
//!
//! Two user-rebindable slots (toggle Island, open Dashboard) are stored in SQLite and
//! registered through the global-shortcut plugin. Changing a combo re-registers live;
//! an invalid or already-taken combo is rejected and the previous one is restored, so
//! the app never ends up with a broken/claimed hotkey (plan §8, §10).

use serde::Serialize;
use tauri::AppHandle;
use tauri_plugin_global_shortcut::{GlobalShortcutExt, ShortcutState};

use crate::core::window;

/// The two rebindable slots. Keys are the persisted settings keys.
pub const KEY_ISLAND: &str = "hotkey_island";
pub const KEY_DASHBOARD: &str = "hotkey_dashboard";

pub const DEFAULT_ISLAND: &str = "Ctrl+Alt+I";
pub const DEFAULT_DASHBOARD: &str = "Ctrl+Alt+D";

/// In-memory snapshot of the active combos (kept in sync with SQLite).
#[derive(Clone, Debug)]
pub struct HotkeyState {
    pub island: String,
    pub dashboard: String,
}

impl Default for HotkeyState {
    fn default() -> Self {
        Self {
            island: DEFAULT_ISLAND.to_string(),
            dashboard: DEFAULT_DASHBOARD.to_string(),
        }
    }
}

/// Wire format for the frontend.
#[derive(Serialize)]
pub struct HotkeyInfo {
    pub island: String,
    pub dashboard: String,
}

pub fn to_info(st: &HotkeyState) -> HotkeyInfo {
    HotkeyInfo {
        island: st.island.clone(),
        dashboard: st.dashboard.clone(),
    }
}

/// Clear all registrations and re-register the current combos with their handlers.
pub fn apply(app: &AppHandle, st: &HotkeyState) -> Result<(), String> {
    let gs = app.global_shortcut();
    gs.unregister_all().map_err(|e| e.to_string())?;

    let island = st.island.clone();
    let dashboard = st.dashboard.clone();

    gs.on_shortcut(island.as_str(), |app, _sc, event| {
        if event.state() == ShortcutState::Pressed {
            window::toggle_island(app);
        }
    })
    .map_err(|e| format!("island hotkey: {e}"))?;

    gs.on_shortcut(dashboard.as_str(), |app, _sc, event| {
        if event.state() == ShortcutState::Pressed {
            window::open_dashboard_window(app);
        }
    })
    .map_err(|e| format!("dashboard hotkey: {e}"))?;

    Ok(())
}

/// Load persisted combos (falling back to defaults) for use at startup.
pub fn load_from_db(db: &crate::persistence::Db) -> HotkeyState {
    let read = |key: &str, fallback: &str| -> String {
        db.get_setting(key).ok().flatten().unwrap_or_else(|| fallback.to_string())
    };
    HotkeyState {
        island: read(KEY_ISLAND, DEFAULT_ISLAND),
        dashboard: read(KEY_DASHBOARD, DEFAULT_DASHBOARD),
    }
}

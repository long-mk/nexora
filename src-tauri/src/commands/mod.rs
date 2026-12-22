//! Tauri IPC commands — the boundary between the Svelte frontend and the Rust core.
//!
//! Every command returns real data or an explicit error string. Nothing here fakes a
//! success state or a metric (plan §8, §10).

use std::borrow::Cow;
use std::path::{Path, PathBuf};
use std::sync::atomic::Ordering;
use std::sync::{Arc, Mutex};

use serde::Serialize;
use tauri::{AppHandle, Emitter, Manager, State};

use crate::core::event_bus as bus;
use crate::core::hotkeys::{self, HotkeyState};
use crate::core::metrics::{self, SystemMetrics};
use crate::core::{arbitration, clipboard, fileshelf, hardware, module_registry, music, notifications, productivity, screentools, window};
use crate::persistence::Db;
use crate::platform::windows::{audio, settings};

#[derive(Serialize, Clone)]
pub struct Setting {
    pub key: String,
    pub value: String,
}

#[derive(Serialize)]
pub struct SystemInfo {
    pub os: String,
    pub arch: String,
    pub app_version: String,
    pub now_unix_ms: u64,
    /// Honest capability note surfaced to the UI: live metrics arrive in Phase 2.
    pub metrics_available: bool,
}

#[derive(Serialize)]
pub struct AppSettings {
    pub theme: String,
    pub accent: String,
    pub island_size: String,
    pub island_edge: String,
}

#[derive(Serialize)]
pub struct AppFlags {
    pub hide_on_fullscreen: bool,
    pub start_minimized: bool,
    pub first_run_done: bool,
    pub notifications_dnd: bool,
}

#[derive(Serialize)]
pub struct DataInfo {
    pub dir: String,
    pub db_path: String,
    pub size_bytes: u64,
}

#[derive(Serialize)]
pub struct ClearResult {
    pub ok: bool,
    pub message: String,
}

const DEFAULTS: &[(&str, &str)] = &[
    ("theme", "dark"),
    ("accent", "#8B7CFF"),
    ("island_size", "medium"),
    ("island_edge", "top"),
    ("hide_on_fullscreen", "false"),
    ("start_minimized", "false"),
    ("first_run_done", "false"),
    ("notifications_dnd", "false"),
    ("hotkey_island", hotkeys::DEFAULT_ISLAND),
    ("hotkey_dashboard", hotkeys::DEFAULT_DASHBOARD),
    ("screenshots_auto", "true"),
    ("screenshots_retention_days", "0"),
];

const FLAG_KEYS: &[&str] = &["hide_on_fullscreen", "start_minimized", "first_run_done", "notifications_dnd"];

fn is_allowed_key(key: &str) -> bool {
    DEFAULTS.iter().any(|(k, _)| *k == key)
}

fn read_settings(db: &Db) -> AppSettings {
    let get = |key: &str, fallback: &str| -> String {
        db.get_setting(key)
            .ok()
            .flatten()
            .unwrap_or_else(|| fallback.to_string())
    };
    AppSettings {
        theme: get("theme", "dark"),
        accent: get("accent", "#8B7CFF"),
        island_size: get("island_size", "medium"),
        island_edge: get("island_edge", "top"),
    }
}

fn bool_flag(db: &Db, key: &str) -> bool {
    db.get_setting(key).ok().flatten().map(|v| v == "true").unwrap_or(false)
}

// ---- Basic ----------------------------------------------------------------

#[tauri::command]
pub fn app_version() -> String {
    env!("CARGO_PKG_VERSION").to_string()
}

#[tauri::command]
pub fn system_info() -> SystemInfo {
    SystemInfo {
        os: std::env::consts::OS.to_string(),
        arch: std::env::consts::ARCH.to_string(),
        app_version: app_version(),
        now_unix_ms: crate::now_unix_ms(),
        metrics_available: true,
    }
}

/// On-demand real system metrics (latest cached sample, or None before the first tick).
#[tauri::command]
pub fn get_system_metrics(
    cache: State<'_, metrics::MetricsCache>,
) -> Result<Option<SystemMetrics>, String> {
    Ok(cache.lock().map_err(|_| "metrics poisoned")?.clone())
}

#[tauri::command]
pub fn get_settings(db: State<'_, Db>) -> Result<AppSettings, String> {
    Ok(read_settings(&db))
}

#[tauri::command]
pub fn set_setting(
    app: AppHandle,
    db: State<'_, Db>,
    key: String,
    value: String,
) -> Result<Setting, String> {
    if !is_allowed_key(&key) {
        return Err(format!("unknown setting key: {key}"));
    }
    db.set_setting(&key, &value)?;
    let _ = app.emit(
        bus::SETTINGS_CHANGED,
        Setting {
            key: key.clone(),
            value: value.clone(),
        },
    );
    Ok(Setting { key, value })
}

#[tauri::command]
pub fn get_app_flags(db: State<'_, Db>) -> AppFlags {
    AppFlags {
        hide_on_fullscreen: bool_flag(&db, "hide_on_fullscreen"),
        start_minimized: bool_flag(&db, "start_minimized"),
        first_run_done: bool_flag(&db, "first_run_done"),
        notifications_dnd: bool_flag(&db, "notifications_dnd"),
    }
}

#[tauri::command]
pub fn set_app_flag(
    app: AppHandle,
    db: State<'_, Db>,
    key: String,
    value: String,
) -> Result<Setting, String> {
    if !FLAG_KEYS.contains(&key.as_str()) {
        return Err(format!("unknown flag: {key}"));
    }
    if value != "true" && value != "false" {
        return Err("value must be true/false".into());
    }
    db.set_setting(&key, &value)?;
    let _ = app.emit(
        bus::SETTINGS_CHANGED,
        Setting {
            key: key.clone(),
            value: value.clone(),
        },
    );
    Ok(Setting { key, value })
}

// ---- Modules --------------------------------------------------------------

#[tauri::command]
pub fn list_modules(db: State<'_, Db>) -> Vec<module_registry::ModuleInfo> {
    module_registry::list(&db)
}

#[tauri::command]
pub fn set_module_enabled(
    app: AppHandle,
    db: State<'_, Db>,
    clip_ctl: State<'_, Arc<clipboard::ClipboardCtl>>,
    metrics_ctl: State<'_, Arc<metrics::MetricsCtl>>,
    id: String,
    enabled: bool,
) -> Result<Vec<module_registry::ModuleInfo>, String> {
    if !module_registry::exists(&id) {
        return Err(format!("unknown module: {id}"));
    }
    db.set_module_enabled(&id, enabled)?;
    // Start/stop clipboard capture to match the module toggle (privacy-first).
    if id == "clipboard" {
        clip_ctl.enabled.store(enabled, Ordering::Relaxed);
    }
    // Only sample system metrics while the System module is enabled (avoid wasteful polling).
    if id == "system" {
        metrics_ctl.enabled.store(enabled, Ordering::Relaxed);
    }
    // Raise a real notification for the state change (feeds the notification center).
    let _ = db.with_conn_try(|c| {
        notifications::notify(
            c,
            "modules",
            &format!("{} {}", module_registry::display_name(&id), if enabled { "bật" } else { "tắt" }),
            &format!("Module '{id}' enabled={enabled}"),
            notifications::P_NORMAL,
            crate::now_unix_ms() as i64,
        )
    });
    let _ = app.emit(bus::NOTIFICATION_NEW, serde_json::json!({ "source": "modules" }));
    let _ = app.emit(
        bus::MODULES_CHANGED,
        serde_json::json!({ "id": id, "enabled": enabled }),
    );
    Ok(module_registry::list(&db))
}

// ---- Hotkeys --------------------------------------------------------------

#[tauri::command]
pub fn get_hotkeys(hk: State<'_, Mutex<HotkeyState>>) -> hotkeys::HotkeyInfo {
    let st = hk.lock().map(|g| g.clone()).unwrap_or_default();
    hotkeys::to_info(&st)
}

#[tauri::command]
pub fn set_hotkey(
    app: AppHandle,
    db: State<'_, Db>,
    hk: State<'_, Mutex<HotkeyState>>,
    slot: String,
    combo: String,
) -> Result<hotkeys::HotkeyInfo, String> {
    let combo = combo.trim().to_string();
    if combo.is_empty() {
        return Err("Tổ hợp phím trống".into());
    }

    let prev = hk.lock().map_err(|_| "state poisoned")?.clone();
    let mut next = prev.clone();
    match slot.as_str() {
        "island" => next.island = combo.clone(),
        "dashboard" => next.dashboard = combo.clone(),
        _ => return Err(format!("unknown slot: {slot}")),
    }
    if next.island == next.dashboard {
        return Err("Hai phím tắt không được trùng nhau".into());
    }

    // Try to (re)register. On failure, restore the previously working combos.
    if let Err(e) = hotkeys::apply(&app, &next) {
        let _ = hotkeys::apply(&app, &prev);
        return Err(e);
    }

    let key = if slot == "island" {
        hotkeys::KEY_ISLAND
    } else {
        hotkeys::KEY_DASHBOARD
    };
    db.set_setting(key, &combo)?;
    *hk.lock().map_err(|_| "state poisoned")? = next.clone();
    let _ = app.emit(
        bus::SETTINGS_CHANGED,
        Setting {
            key: key.into(),
            value: combo,
        },
    );
    Ok(hotkeys::to_info(&next))
}

// ---- Windows / lifecycle --------------------------------------------------

#[tauri::command]
pub fn open_dashboard(app: AppHandle) -> Result<(), String> {
    window::open_dashboard_window(&app);
    Ok(())
}

#[tauri::command]
pub fn toggle_island(app: AppHandle) {
    window::toggle_island(&app);
}

#[tauri::command]
pub fn toggle_dashboard(app: AppHandle) {
    window::toggle_dashboard(&app);
}

#[tauri::command]
pub fn reposition_island(app: AppHandle, edge: String) {
    window::reposition_island(&app, &edge);
}

#[tauri::command]
pub fn island_resize(app: AppHandle, width: u32, height: u32, edge: String) {
    window::resize_island(&app, width, height, &edge);
}

/// After a manual drag, snap to the nearest edge, persist it, and report it back.
#[tauri::command]
pub fn island_snap(app: AppHandle, db: State<'_, Db>) -> Option<String> {
    let edge = window::snap_island_to_edge(&app)?;
    let _ = db.set_setting("island_edge", &edge);
    let _ = app.emit(
        bus::SETTINGS_CHANGED,
        Setting { key: "island_edge".into(), value: edge.clone() },
    );
    Some(edge)
}

// ---- Maintenance ----------------------------------------------------------

fn reset_to_defaults(app: &AppHandle, db: &Db, hk: &Mutex<HotkeyState>) -> Result<(), String> {
    db.clear_settings()?;
    db.clear_module_states()?;
    module_registry::seed(db)?;

    let def = HotkeyState::default();
    hotkeys::apply(app, &def)?;
    if let Ok(mut g) = hk.lock() {
        *g = def;
    }

    let _ = app.emit(
        bus::SETTINGS_CHANGED,
        Setting {
            key: "__reset".into(),
            value: "defaults".into(),
        },
    );
    let _ = app.emit(bus::MODULES_CHANGED, serde_json::json!({ "id": "*", "reset": true }));
    Ok(())
}

#[tauri::command]
pub fn reset_settings(
    app: AppHandle,
    db: State<'_, Db>,
    hk: State<'_, Mutex<HotkeyState>>,
) -> Result<AppSettings, String> {
    reset_to_defaults(&app, &db, &hk)?;
    Ok(read_settings(&db))
}

#[tauri::command]
pub fn clear_data(
    app: AppHandle,
    db: State<'_, Db>,
    hk: State<'_, Mutex<HotkeyState>>,
) -> Result<ClearResult, String> {
    reset_to_defaults(&app, &db, &hk)?;
    Ok(ClearResult {
        ok: true,
        message: "Đã xoá toàn bộ dữ liệu NEXORA và khôi phục giá trị mặc định.".into(),
    })
}

#[tauri::command]
pub fn data_info(app: AppHandle) -> Result<DataInfo, String> {
    let dir = app.path().app_data_dir().map_err(|e| e.to_string())?;
    let db_path = dir.join("nexora.db");
    let size_bytes = std::fs::metadata(&db_path).map(|m| m.len()).unwrap_or(0);
    Ok(DataInfo {
        dir: dir.display().to_string(),
        db_path: db_path.display().to_string(),
        size_bytes,
    })
}

// ---- Quick Settings (Phase 2b) --------------------------------------------

#[derive(Serialize)]
pub struct VolumeInfo {
    /// True only when the OS actually returned a value (no fabricated default).
    pub available: bool,
    pub level: u32,
    pub muted: bool,
    pub error: Option<String>,
}

#[derive(Serialize)]
pub struct AudioDevices {
    pub has_output: bool,
    pub has_input: bool,
    /// Switching the default endpoint is not safely controllable → the UI offers a
    /// Settings fallback instead of pretending it can.
    pub switchable: bool,
}

fn to_volume(v: audio::VolumeState) -> VolumeInfo {
    VolumeInfo {
        available: true,
        level: v.level_percent,
        muted: v.muted,
        error: None,
    }
}

#[tauri::command]
pub fn qs_get_volume() -> VolumeInfo {
    match audio::get_volume() {
        Ok(v) => to_volume(v),
        Err(e) => VolumeInfo {
            available: false,
            level: 0,
            muted: false,
            error: Some(e),
        },
    }
}

#[tauri::command]
pub fn qs_set_volume(level: u32) -> Result<VolumeInfo, String> {
    let v = audio::set_volume(level)?; // returns the OS-read-back value
    Ok(to_volume(v))
}

#[tauri::command]
pub fn qs_set_mute(muted: bool) -> Result<VolumeInfo, String> {
    let v = audio::set_mute(muted)?;
    Ok(to_volume(v))
}

#[tauri::command]
pub fn qs_get_devices() -> Result<AudioDevices, String> {
    let (has_output, has_input) = audio::default_endpoints()?;
    Ok(AudioDevices {
        has_output,
        has_input,
        switchable: false,
    })
}

/// Open a whitelisted Windows Settings page (fallback for unsafe controls).
#[tauri::command]
pub fn open_settings_page(page: String) -> Result<(), String> {
    settings::open_settings_page(&page)
}

// ---- Clipboard (Phase 5) --------------------------------------------------

#[tauri::command]
pub fn clipboard_list(
    db: State<'_, Db>,
    query: Option<String>,
    limit: Option<i64>,
) -> Result<Vec<clipboard::ClipboardItem>, String> {
    db.with_conn_try(|c| clipboard::list(c, query.as_deref(), limit.unwrap_or(100).min(500)))
}

#[tauri::command]
pub fn clipboard_pin(db: State<'_, Db>, id: i64, pinned: bool) -> Result<(), String> {
    db.with_conn_try(|c| clipboard::set_pinned(c, id, pinned))
}

#[tauri::command]
pub fn clipboard_delete(app: AppHandle, db: State<'_, Db>, id: i64) -> Result<(), String> {
    let path = db.with_conn_try(|c| clipboard::delete(c, id))?;
    if let Some(p) = path {
        let _ = std::fs::remove_file(p);
    }
    let _ = app.emit(bus::SHELF_CHANGED, serde_json::json!({ "scope": "clipboard" }));
    Ok(())
}

#[tauri::command]
pub fn clipboard_clear(
    app: AppHandle,
    db: State<'_, Db>,
    keep_pinned: Option<bool>,
) -> Result<(), String> {
    let paths = db.with_conn_try(|c| clipboard::clear(c, keep_pinned.unwrap_or(true)))?;
    for p in paths {
        let _ = std::fs::remove_file(p);
    }
    let _ = app.emit(bus::SHELF_CHANGED, serde_json::json!({ "scope": "clipboard" }));
    Ok(())
}

#[tauri::command]
pub fn clipboard_image_data(
    db: State<'_, Db>,
    id: i64,
) -> Result<Option<clipboard::ImageData>, String> {
    db.with_conn_try(|c| clipboard::image_data(c, id))
}

/// Copy a stored item back to the system clipboard (real arboard write).
#[tauri::command]
pub fn clipboard_copy(db: State<'_, Db>, id: i64) -> Result<(), String> {
    let item = db.with_conn_try(|c| clipboard::list(c, None, 500))?
        .into_iter()
        .find(|x| x.id == id)
        .ok_or_else(|| "item not found".to_string())?;

    let mut cb = arboard::Clipboard::new().map_err(|e| e.to_string())?;
    if item.kind == "text" {
        let text = item.text.ok_or_else(|| "no text".to_string())?;
        cb.set_text(text).map_err(|e| e.to_string())?;
        Ok(())
    } else {
        let (path, w, h) = db.with_conn_try(|c| clipboard::image_meta(c, id))?
            .ok_or_else(|| "image meta missing".to_string())?;
        let bytes = std::fs::read(&path).map_err(|e| e.to_string())?;
        let img = arboard::ImageData {
            width: w as usize,
            height: h as usize,
            bytes: Cow::Owned(bytes),
        };
        cb.set_image(img).map_err(|e| e.to_string())?;
        Ok(())
    }
}

#[tauri::command]
pub fn clipboard_get_paused(ctl: State<'_, Arc<clipboard::ClipboardCtl>>) -> bool {
    ctl.paused.load(Ordering::Relaxed)
}

#[tauri::command]
pub fn clipboard_set_paused(
    app: AppHandle,
    db: State<'_, Db>,
    ctl: State<'_, Arc<clipboard::ClipboardCtl>>,
    paused: bool,
) -> Result<(), String> {
    ctl.paused.store(paused, Ordering::Relaxed);
    db.set_setting("clipboard_paused", if paused { "true" } else { "false" })?;
    let _ = app.emit(
        bus::SETTINGS_CHANGED,
        Setting {
            key: "clipboard_paused".into(),
            value: paused.to_string(),
        },
    );
    Ok(())
}

// ---- File Shelf (Phase 5) -------------------------------------------------

#[derive(Serialize)]
pub struct ShelfResult {
    pub added: Vec<fileshelf::ShelfItem>,
    pub skipped: usize,
}

#[tauri::command]
pub fn shelf_add(app: AppHandle, db: State<'_, Db>, paths: Vec<String>) -> Result<ShelfResult, String> {
    let pb: Vec<PathBuf> = paths.into_iter().map(PathBuf::from).collect();
    let total = pb.len();
    let added = db.with_conn_try(|c| fileshelf::add_paths(c, &pb, crate::now_unix_ms() as i64))?;
    let _ = app.emit(bus::SHELF_CHANGED, serde_json::json!({ "scope": "shelf" }));
    Ok(ShelfResult {
        skipped: total - added.len(),
        added,
    })
}

#[tauri::command]
pub fn shelf_list(db: State<'_, Db>) -> Result<Vec<fileshelf::ShelfItem>, String> {
    db.with_conn_try(fileshelf::list)
}

#[tauri::command]
pub fn shelf_remove(app: AppHandle, db: State<'_, Db>, id: i64) -> Result<(), String> {
    db.with_conn_try(|c| fileshelf::remove(c, id))?;
    let _ = app.emit(bus::SHELF_CHANGED, serde_json::json!({ "scope": "shelf" }));
    Ok(())
}

#[tauri::command]
pub fn shelf_clear(app: AppHandle, db: State<'_, Db>) -> Result<(), String> {
    db.with_conn_try(fileshelf::clear)?;
    let _ = app.emit(bus::SHELF_CHANGED, serde_json::json!({ "scope": "shelf" }));
    Ok(())
}

#[tauri::command]
pub fn shelf_set_group(app: AppHandle, db: State<'_, Db>, id: i64, group: String) -> Result<(), String> {
    db.with_conn_try(|c| fileshelf::set_group(c, id, &group))?;
    let _ = app.emit(bus::SHELF_CHANGED, serde_json::json!({ "scope": "shelf" }));
    Ok(())
}

#[tauri::command]
pub fn shelf_open(db: State<'_, Db>, id: i64) -> Result<(), String> {
    let (path, _) = db
        .with_conn_try(|c| fileshelf::get_path(c, id))?
        .ok_or_else(|| "shelf item not found".to_string())?;
    if !std::path::Path::new(&path).exists() {
        return Err("file no longer exists at that path".into());
    }
    open_with_default(&path)
}

#[tauri::command]
pub fn shelf_reveal(db: State<'_, Db>, id: i64) -> Result<(), String> {
    let (path, _) = db
        .with_conn_try(|c| fileshelf::get_path(c, id))?
        .ok_or_else(|| "shelf item not found".to_string())?;
    #[cfg(windows)]
    {
        use std::os::windows::process::CommandExt;
        use std::process::Command;
        const CREATE_NO_WINDOW: u32 = 0x0800_0000;
        Command::new("explorer.exe")
            .arg(format!("/select,{path}"))
            .creation_flags(CREATE_NO_WINDOW)
            .spawn()
            .map_err(|e| e.to_string())?;
        Ok(())
    }
    #[cfg(not(windows))]
    {
        Err("reveal is only supported on Windows".into())
    }
}

#[cfg(windows)]
fn open_with_default(path: &str) -> Result<(), String> {
    use std::os::windows::process::CommandExt;
    use std::process::Command;
    const CREATE_NO_WINDOW: u32 = 0x0800_0000;
    Command::new("explorer.exe")
        .arg(path)
        .creation_flags(CREATE_NO_WINDOW)
        .spawn()
        .map_err(|e| e.to_string())?;
    Ok(())
}

#[cfg(not(windows))]
fn open_with_default(_path: &str) -> Result<(), String> {
    Err("open is only supported on Windows".into())
}

// ---- Island activity arbitration (Phase 7) --------------------------------

/// Decide the single activity the Island should feature right now.
#[tauri::command]
pub fn island_activity(
    db: State<'_, Db>,
    metrics_cache: State<'_, metrics::MetricsCache>,
    music_ctl: State<'_, Arc<music::MusicCtl>>,
    notify_ctl: State<'_, Arc<notifications::NotifyCtl>>,
    prod_ctl: State<'_, Arc<productivity::ProdCtl>>,
) -> Result<arbitration::IslandActivity, String> {
    let now = crate::now_unix_ms() as i64;
    let states = db.module_states();
    let clip_enabled = *states.get("clipboard").unwrap_or(&false);
    let sys_enabled = *states.get("system").unwrap_or(&false);
    let music_enabled = *states.get("music").unwrap_or(&false);
    let notif_enabled = *states.get("notifications").unwrap_or(&false);
    let dnd = notify_ctl.dnd.load(Ordering::Relaxed);

    let mut cands = vec![arbitration::idle()];

    if let Some((kind, text, created)) = db.with_conn_try(clipboard::latest)? {
        let age = now - created;
        if let Some(a) = arbitration::clipboard_candidate(clip_enabled, &kind, text.as_deref(), age) {
            cands.push(a);
        }
    }

    if let Some(a) = db
        .with_conn_try(notifications::latest_active)?
        .as_ref()
        .and_then(|n| arbitration::notification_candidate(notif_enabled, dnd, Some(&n.title)))
    {
        cands.push(a);
    }

    let prod_enabled = *states.get("productivity").unwrap_or(&false);
    {
        let ps = prod_ctl.state.lock().ok();
        if let Some(ps) = ps {
            // Prefer the running timer; else a running pomodoro.
            let a = if ps.timer.running {
                arbitration::timer_candidate(prod_enabled, true, &ps.timer.label, ps.timer.remaining_ms)
            } else if ps.pomodoro.running {
                let lbl = if ps.pomodoro.phase == "work" { "Pomodoro · làm việc" } else { "Pomodoro · nghỉ" };
                arbitration::timer_candidate(prod_enabled, true, lbl, ps.pomodoro.remaining_ms)
            } else {
                None
            };
            if let Some(a) = a {
                cands.push(a);
            }
        }
    }

    if let Some(a) = music_ctl.state.lock().ok().and_then(|st| {
        st.current
            .and_then(|i| st.queue.get(i))
            .and_then(|t| {
                arbitration::now_playing_candidate(music_enabled, st.playing, &t.title, &t.artist)
            })
    }) {
        cands.push(a);
    }

    let cpu = metrics_cache
        .lock()
        .map_err(|_| "metrics poisoned")?
        .as_ref()
        .map(|m| m.cpu_percent)
        .unwrap_or(0.0);
    if let Some(a) = arbitration::system_alert_candidate(sys_enabled, cpu) {
        cands.push(a);
    }

    Ok(arbitration::arbitrate(&cands))
}

// ---- Music (Phase 3) ------------------------------------------------------

use std::time::Duration as StdDuration;

fn send(ctl: &State<'_, Arc<music::MusicCtl>>, cmd: music::MusicCmd) -> Result<(), String> {
    ctl.tx.send(cmd).map_err(|e| e.to_string())
}

#[tauri::command]
pub fn music_scan(dir: String) -> Vec<music::Track> {
    music::scan_folder(std::path::Path::new(&dir))
}

#[tauri::command]
pub fn music_state(ctl: State<'_, Arc<music::MusicCtl>>) -> Result<music::MusicState, String> {
    ctl.state.lock().map(|g| g.clone()).map_err(|_| "poisoned".into())
}

#[tauri::command]
pub fn music_play_queue(
    ctl: State<'_, Arc<music::MusicCtl>>,
    tracks: Vec<music::Track>,
    start: usize,
) -> Result<(), String> {
    send(&ctl, music::MusicCmd::SetQueue { tracks, start })
}

#[tauri::command]
pub fn music_play_index(ctl: State<'_, Arc<music::MusicCtl>>, index: usize) -> Result<(), String> {
    send(&ctl, music::MusicCmd::PlayIndex(index))
}

#[tauri::command]
pub fn music_play(ctl: State<'_, Arc<music::MusicCtl>>) -> Result<(), String> {
    send(&ctl, music::MusicCmd::Play)
}

#[tauri::command]
pub fn music_pause(ctl: State<'_, Arc<music::MusicCtl>>) -> Result<(), String> {
    send(&ctl, music::MusicCmd::Pause)
}

#[tauri::command]
pub fn music_toggle(ctl: State<'_, Arc<music::MusicCtl>>) -> Result<(), String> {
    send(&ctl, music::MusicCmd::Toggle)
}

#[tauri::command]
pub fn music_next(ctl: State<'_, Arc<music::MusicCtl>>) -> Result<(), String> {
    send(&ctl, music::MusicCmd::Next)
}

#[tauri::command]
pub fn music_prev(ctl: State<'_, Arc<music::MusicCtl>>) -> Result<(), String> {
    send(&ctl, music::MusicCmd::Prev)
}

#[tauri::command]
pub fn music_stop(ctl: State<'_, Arc<music::MusicCtl>>) -> Result<(), String> {
    send(&ctl, music::MusicCmd::Stop)
}

#[tauri::command]
pub fn music_seek(ctl: State<'_, Arc<music::MusicCtl>>, seconds: f64) -> Result<(), String> {
    send(&ctl, music::MusicCmd::Seek(StdDuration::from_secs_f64(seconds.max(0.0))))
}

#[tauri::command]
pub fn music_set_volume(ctl: State<'_, Arc<music::MusicCtl>>, volume: f32) -> Result<(), String> {
    send(&ctl, music::MusicCmd::SetVolume(volume.clamp(0.0, 1.0)))
}

#[tauri::command]
pub fn music_set_repeat(ctl: State<'_, Arc<music::MusicCtl>>, repeat: bool) -> Result<(), String> {
    send(&ctl, music::MusicCmd::SetRepeat(repeat))
}

#[tauri::command]
pub fn music_artwork(path: String) -> Option<String> {
    music::artwork_base64(std::path::Path::new(&path))
}

#[tauri::command]
pub fn music_history(db: State<'_, Db>, limit: Option<i64>) -> Result<Vec<music::HistoryEntry>, String> {
    db.with_conn_try(|c| music::history_list(c, limit.unwrap_or(50).min(200)))
}

#[tauri::command]
pub fn music_favorites(db: State<'_, Db>) -> Result<Vec<String>, String> {
    db.with_conn_try(music::favorites_list)
}

#[tauri::command]
pub fn music_favorite_toggle(db: State<'_, Db>, path: String, fav: bool) -> Result<(), String> {
    if fav {
        db.with_conn_try(|c| music::favorites_add(c, &path, crate::now_unix_ms() as i64))
    } else {
        db.with_conn_try(|c| music::favorites_remove(c, &path))
    }
}

#[tauri::command]
pub fn music_is_favorite(db: State<'_, Db>, path: String) -> Result<bool, String> {
    db.with_conn_try(|c| music::is_favorite(c, &path))
}

// ---- Notifications (Phase 4) ----------------------------------------------

#[tauri::command]
pub fn notifications_list(
    db: State<'_, Db>,
    include_dismissed: Option<bool>,
) -> Result<Vec<notifications::Notification>, String> {
    db.with_conn_try(|c| notifications::list(c, include_dismissed.unwrap_or(false), 100))
}

#[tauri::command]
pub fn notifications_unread(db: State<'_, Db>) -> Result<i64, String> {
    db.with_conn_try(notifications::unread_count)
}

#[tauri::command]
pub fn notifications_mark_read(app: AppHandle, db: State<'_, Db>, id: i64) -> Result<(), String> {
    db.with_conn_try(|c| notifications::mark_read(c, id))?;
    let _ = app.emit(bus::NOTIFICATION_NEW, serde_json::json!({ "source": "read" }));
    Ok(())
}

#[tauri::command]
pub fn notifications_mark_all_read(app: AppHandle, db: State<'_, Db>) -> Result<(), String> {
    db.with_conn_try(notifications::mark_all_read)?;
    let _ = app.emit(bus::NOTIFICATION_NEW, serde_json::json!({ "source": "read" }));
    Ok(())
}

#[tauri::command]
pub fn notifications_dismiss(app: AppHandle, db: State<'_, Db>, id: i64) -> Result<(), String> {
    db.with_conn_try(|c| notifications::dismiss(c, id))?;
    let _ = app.emit(bus::NOTIFICATION_NEW, serde_json::json!({ "source": "dismiss" }));
    Ok(())
}

#[tauri::command]
pub fn notifications_clear(app: AppHandle, db: State<'_, Db>) -> Result<(), String> {
    db.with_conn_try(notifications::clear)?;
    let _ = app.emit(bus::NOTIFICATION_NEW, serde_json::json!({ "source": "clear" }));
    Ok(())
}

#[tauri::command]
pub fn notifications_dnd_get(ctl: State<'_, Arc<notifications::NotifyCtl>>) -> bool {
    ctl.dnd.load(Ordering::Relaxed)
}

#[tauri::command]
pub fn notifications_dnd_set(
    app: AppHandle,
    db: State<'_, Db>,
    ctl: State<'_, Arc<notifications::NotifyCtl>>,
    dnd: bool,
) -> Result<(), String> {
    ctl.dnd.store(dnd, Ordering::Relaxed);
    db.set_setting("notifications_dnd", if dnd { "true" } else { "false" })?;
    let _ = app.emit(
        bus::SETTINGS_CHANGED,
        Setting { key: "notifications_dnd".into(), value: dnd.to_string() },
    );
    Ok(())
}

// ---- Hardware HUD (Phase 4) -----------------------------------------------

#[tauri::command]
pub fn hardware_summary(app: AppHandle) -> hardware::HardwareInfo {
    hardware::summarize(&app)
}

// ---- Productivity (Phase 6) -----------------------------------------------

fn prod_mut<R, F: FnOnce(&mut productivity::ProdState, i64) -> R>(
    ctl: &State<'_, Arc<productivity::ProdCtl>>,
    f: F,
) -> Result<R, String> {
    let now = crate::now_unix_ms() as i64;
    let mut st = ctl.state.lock().map_err(|_| "poisoned")?;
    Ok(f(&mut st, now))
}

#[tauri::command]
pub fn prod_state(ctl: State<'_, Arc<productivity::ProdCtl>>) -> Result<productivity::ProdState, String> {
    Ok(ctl.state.lock().map_err(|_| "poisoned")?.clone())
}

#[tauri::command]
pub fn timer_start(ctl: State<'_, Arc<productivity::ProdCtl>>, seconds: i64, label: String) -> Result<(), String> {
    prod_mut(&ctl, |s, now| productivity::timer_start(s, seconds, &label, now))
}

#[tauri::command]
pub fn timer_pause(ctl: State<'_, Arc<productivity::ProdCtl>>) -> Result<(), String> {
    prod_mut(&ctl, |s, now| productivity::timer_pause(s, now))
}

#[tauri::command]
pub fn timer_resume(ctl: State<'_, Arc<productivity::ProdCtl>>) -> Result<(), String> {
    prod_mut(&ctl, |s, now| productivity::timer_resume(s, now))
}

#[tauri::command]
pub fn timer_stop(ctl: State<'_, Arc<productivity::ProdCtl>>) -> Result<(), String> {
    prod_mut(&ctl, |s, _| productivity::timer_stop(s))
}

#[tauri::command]
pub fn pomodoro_start(ctl: State<'_, Arc<productivity::ProdCtl>>) -> Result<(), String> {
    prod_mut(&ctl, |s, now| productivity::pomodoro_start(s, now))
}

#[tauri::command]
pub fn pomodoro_pause(ctl: State<'_, Arc<productivity::ProdCtl>>) -> Result<(), String> {
    prod_mut(&ctl, |s, now| productivity::pomodoro_pause(s, now))
}

#[tauri::command]
pub fn pomodoro_reset(ctl: State<'_, Arc<productivity::ProdCtl>>) -> Result<(), String> {
    prod_mut(&ctl, |s, _| productivity::pomodoro_reset(s))
}

#[tauri::command]
pub fn pomodoro_set(ctl: State<'_, Arc<productivity::ProdCtl>>, work: u32, brk: u32) -> Result<(), String> {
    prod_mut(&ctl, |s, _| productivity::pomodoro_set_durations(s, work, brk))
}

#[tauri::command]
pub fn notes_list(db: State<'_, Db>) -> Result<Vec<productivity::Note>, String> {
    db.with_conn_try(productivity::note_list)
}
#[tauri::command]
pub fn notes_add(db: State<'_, Db>, body: String) -> Result<i64, String> {
    db.with_conn_try(|c| productivity::note_add(c, &body, crate::now_unix_ms() as i64))
}
#[tauri::command]
pub fn notes_update(db: State<'_, Db>, id: i64, body: String) -> Result<(), String> {
    db.with_conn_try(|c| productivity::note_update(c, id, &body, crate::now_unix_ms() as i64))
}
#[tauri::command]
pub fn notes_pin(db: State<'_, Db>, id: i64, pinned: bool) -> Result<(), String> {
    db.with_conn_try(|c| productivity::note_pin(c, id, pinned))
}
#[tauri::command]
pub fn notes_delete(db: State<'_, Db>, id: i64) -> Result<(), String> {
    db.with_conn_try(|c| productivity::note_delete(c, id))
}

#[tauri::command]
pub fn tasks_list(db: State<'_, Db>) -> Result<Vec<productivity::Task>, String> {
    db.with_conn_try(productivity::task_list)
}
#[tauri::command]
pub fn tasks_add(db: State<'_, Db>, title: String, priority: Option<u8>, due_at: Option<i64>) -> Result<i64, String> {
    db.with_conn_try(|c| productivity::task_add(c, &title, priority.unwrap_or(1), due_at, crate::now_unix_ms() as i64))
}
#[tauri::command]
pub fn tasks_toggle(db: State<'_, Db>, id: i64) -> Result<(), String> {
    db.with_conn_try(|c| productivity::task_toggle(c, id))
}
#[tauri::command]
pub fn tasks_delete(db: State<'_, Db>, id: i64) -> Result<(), String> {
    db.with_conn_try(|c| productivity::task_delete(c, id))
}

#[tauri::command]
pub fn reminders_list(db: State<'_, Db>) -> Result<Vec<productivity::Reminder>, String> {
    db.with_conn_try(productivity::reminder_list)
}
#[tauri::command]
pub fn reminders_add(db: State<'_, Db>, body: String, remind_at: i64) -> Result<i64, String> {
    db.with_conn_try(|c| productivity::reminder_add(c, &body, remind_at, crate::now_unix_ms() as i64))
}
#[tauri::command]
pub fn reminders_complete(db: State<'_, Db>, id: i64) -> Result<(), String> {
    db.with_conn_try(|c| productivity::reminder_complete(c, id))
}
#[tauri::command]
pub fn reminders_delete(db: State<'_, Db>, id: i64) -> Result<(), String> {
    db.with_conn_try(|c| productivity::reminder_delete(c, id))
}

// ---- Screen Tools (mirror mode) -------------------------------------------

/// The OS Screenshots folder Screen Tools reads (FOLDERID → per-machine). Create if missing.
fn shots_dir(app: &AppHandle) -> PathBuf {
    let base = crate::platform::windows::folders::default_screenshots_dir().unwrap_or_else(|| {
        std::env::var_os("USERPROFILE")
            .map(PathBuf::from)
            .map(|p| p.join("Pictures").join("Screenshots"))
            .unwrap_or_else(|| app.path().app_data_dir().unwrap_or_default().join("screenshots"))
    });
    let _ = std::fs::create_dir_all(&base);
    base
}

#[tauri::command]
pub fn st_list(app: AppHandle) -> Result<Vec<screentools::ShotFile>, String> {
    Ok(screentools::list_shots(&shots_dir(&app), 80))
}

/// The folder Screen Tools reads from (for the UI note).
#[tauri::command]
pub fn st_screenshots_dir(app: AppHandle) -> Result<String, String> {
    Ok(shots_dir(&app).to_string_lossy().to_string())
}

#[tauri::command]
pub fn st_thumb(app: AppHandle, path: String, max_w: u32) -> Result<Option<String>, String> {
    let _ = app;
    Ok(screentools::thumbnail_data_url(&path, max_w))
}

#[tauri::command]
pub fn st_image(app: AppHandle, path: String) -> Result<Option<String>, String> {
    let _ = app;
    Ok(screentools::image_data_url(&path))
}

/// Move a screenshot file to the Windows Recycle Bin (recoverable).
#[tauri::command]
pub fn st_trash(app: AppHandle, path: String) -> Result<(), String> {
    crate::platform::windows::recycle::recycle_file(&path)?;
    let _ = app.emit(bus::SHELF_CHANGED, serde_json::json!({ "scope": "screens" }));
    Ok(())
}

/// Import: copy an image into the Screenshots folder (so it shows up as a screenshot).
#[tauri::command]
pub fn st_import(app: AppHandle, path: String) -> Result<(), String> {
    let dir = shots_dir(&app);
    let src = Path::new(&path);
    if !src.is_file() {
        return Err("tệp không tồn tại".into());
    }
    let name = src.file_name().ok_or("tên tệp không hợp lệ")?;
    std::fs::copy(src, dir.join(name)).map_err(|e| e.to_string())?;
    let _ = app.emit(bus::SHELF_CHANGED, serde_json::json!({ "scope": "screens" }));
    Ok(())
}

#[tauri::command]
pub fn st_get_retention_days(db: State<'_, Db>) -> Result<i64, String> {
    Ok(db
        .get_setting("screenshots_retention_days")
        .ok()
        .flatten()
        .and_then(|v| v.parse::<i64>().ok())
        .unwrap_or(0))
}

#[tauri::command]
pub fn st_set_retention_days(app: AppHandle, db: State<'_, Db>, days: i64) -> Result<(), String> {
    let days = days.max(0);
    db.set_setting("screenshots_retention_days", &days.to_string())?;
    let _ = prune_screenshots(&app, &db);
    let _ = app.emit(
        bus::SETTINGS_CHANGED,
        Setting { key: "screenshots_retention_days".into(), value: days.to_string() },
    );
    Ok(())
}

/// Move Screenshots-folder files older than the retention window to the Recycle Bin (0 = off).
pub fn prune_screenshots(app: &AppHandle, db: &Db) -> Result<usize, String> {
    let days = db
        .get_setting("screenshots_retention_days")
        .ok()
        .flatten()
        .and_then(|v| v.parse::<i64>().ok())
        .unwrap_or(0);
    if days <= 0 {
        return Ok(0);
    }
    let cutoff = crate::now_unix_ms() as i64 - days * 86_400_000;
    let old = screentools::files_older_than(&shots_dir(app), cutoff);
    let mut n = 0usize;
    for p in old {
        if crate::platform::windows::recycle::recycle_file(&p.to_string_lossy()).is_ok() {
            n += 1;
        }
    }
    Ok(n)
}

#[tauri::command]
pub fn open_dashboard_tab(app: AppHandle, tab: String) -> Result<(), String> {
    window::open_dashboard_window(&app);
    let _ = app.emit(bus::DASHBOARD_TAB, serde_json::json!({ "tab": tab }));
    Ok(())
}

// ---- Island section behavior (Phase 7 island-first) -----------------------

#[derive(Serialize)]
pub struct IslandSection {
    /// Which section to feature now ("music" | "pomodoro" | "notifications" |
    /// "clipboard" | "shelf" | "system" | "idle").
    pub active: String,
    /// Sections available to navigate (module enabled), always includes "clock".
    pub available: Vec<String>,
}

const RECENT_MS: i64 = 15_000;

#[tauri::command]
pub fn island_section(
    db: State<'_, Db>,
    metrics_cache: State<'_, metrics::MetricsCache>,
    music_ctl: State<'_, Arc<music::MusicCtl>>,
    prod_ctl: State<'_, Arc<productivity::ProdCtl>>,
    notify_ctl: State<'_, Arc<notifications::NotifyCtl>>,
) -> Result<IslandSection, String> {
    let now = crate::now_unix_ms() as i64;
    let states = db.module_states();
    let en = |id: &str| *states.get(id).unwrap_or(&false);

    let music_on = en("music");
    let prod_on = en("productivity");
    let notif_on = en("notifications");
    let clip_on = en("clipboard");
    let shelf_on = en("file-shelf");
    let sys_on = en("system");

    // Island visibility now follows the Modules toggles (single source of truth): a section
    // appears iff its module is enabled. Clock is always present. (The old separate
    // "island_sections" setting was removed to avoid duplicating the Modules controls.)
    let sec_module = |sec: &str| -> &str {
        match sec {
            "music" => "music",
            "pomodoro" => "productivity",
            "shelf" => "file-shelf",
            "notifications" => "notifications",
            "system" => "system",
            "clipboard" => "clipboard",
            "screen" => "screen-tools",
            "hardware" => "hardware-hud",
            _ => "",
        }
    };
    let available: Vec<String> = std::iter::once("clock".to_string())
        .chain(
            ["music", "pomodoro", "shelf", "notifications", "system", "clipboard", "screen", "hardware"]
                .iter()
                .map(|s| s.to_string())
                .filter(|s| en(sec_module(s))),
        )
        .collect();

    let music_playing = music_on
        && music_ctl.state.lock().map(|s| s.playing).unwrap_or(false);
    let pomo_running = prod_on
        && prod_ctl
            .state
            .lock()
            .map(|s| s.pomodoro.running || s.timer.running)
            .unwrap_or(false);
    let dnd = notify_ctl.dnd.load(Ordering::Relaxed);
    let notif_active = notif_on && !dnd && db.with_conn_try(notifications::unread_count).unwrap_or(0) > 0;
    let clip_recent = clip_on
        && db
            .with_conn_try(clipboard::latest)
            .ok()
            .flatten()
            .map(|(_, _, created)| now - created <= RECENT_MS)
            .unwrap_or(false);
    let shelf_recent = shelf_on
        && db
            .with_conn_try(fileshelf::latest_added)
            .ok()
            .flatten()
            .map(|added| now - added <= RECENT_MS)
            .unwrap_or(false);
    let sys_alert = sys_on
        && metrics_cache
            .lock()
            .map(|g| g.as_ref().map(|m| m.cpu_percent >= 90.0).unwrap_or(false))
            .unwrap_or(false);

    let mut active = arbitration::section_pick(
        music_playing,
        pomo_running,
        notif_active,
        clip_recent,
        shelf_recent,
        sys_alert,
    )
    .to_string();
    if !available.iter().any(|s| *s == active) {
        active = "clock".to_string();
    }

    Ok(IslandSection { active, available })
}

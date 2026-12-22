// NEXORA — Phase 1: Core Foundation + Dynamic Island shell.
//
// Wires together the application core: SQLite persistence, the module registry,
// window management (frameless/transparent/topmost island + dashboard), the system
// tray, dynamic global shortcuts, single-instance behaviour and the typed event bus.
//
// Honesty rule from the master plan: no feature reports success it cannot prove,
// and no metric is fabricated. Anything Windows does not expose is reported as
// unavailable by the frontend, not invented here.

mod commands;
mod core;
mod persistence;
mod platform;

use std::sync::atomic::AtomicBool;
use std::sync::mpsc::channel;
use std::sync::{Arc, Mutex};
use std::time::Duration;

use tauri::menu::{Menu, MenuItem};
use tauri::tray::{MouseButton, MouseButtonState, TrayIconBuilder, TrayIconEvent};
use tauri::{AppHandle, Emitter, Manager};

use crate::core::event_bus as bus;
use crate::core::{clipboard, hotkeys, metrics, music, notifications, productivity};
use crate::core::{module_registry, window};
use crate::persistence::Db;

pub fn run() {
    tauri::Builder::default()
        // Single instance: a second launch focuses the Dashboard instead of opening a
        // duplicate Island.
        .plugin(tauri_plugin_single_instance::init(|app, _argv, _cwd| {
            window::open_dashboard_window(app);
        }))
        .plugin(tauri_plugin_opener::init())
        .plugin(tauri_plugin_dialog::init())
        .plugin(tauri_plugin_global_shortcut::Builder::new().build())
        .plugin(tauri_plugin_autostart::init(
            tauri_plugin_autostart::MacosLauncher::LaunchAgent,
            Some(vec!["--minimized"]),
        ))
        .setup(|app| {
            let handle = app.handle().clone();

            // 1. Persistence + registry seed (idempotent).
            let db = Db::open(&handle)?;
            module_registry::seed(&db)?;
            module_registry::sync_defaults(&db)?;

            // 2. Load persisted hotkeys + startup flag before the DB is moved.
            let hk = hotkeys::load_from_db(&db);
            let start_minimized = db
                .get_setting("start_minimized")
                .ok()
                .flatten()
                .map(|v| v == "true")
                .unwrap_or(false);
            let clip_paused = db
                .get_setting("clipboard_paused")
                .ok()
                .flatten()
                .map(|v| v == "true")
                .unwrap_or(false);
            let clip_enabled = db
                .module_states()
                .get("clipboard")
                .copied()
                .unwrap_or(false);
            let sys_enabled = db
                .module_states()
                .get("system")
                .copied()
                .unwrap_or(true);
            let first_run_done = db
                .get_setting("first_run_done")
                .ok()
                .flatten()
                .map(|v| v == "true")
                .unwrap_or(false);
            let notif_dnd = db
                .get_setting("notifications_dnd")
                .ok()
                .flatten()
                .map(|v| v == "true")
                .unwrap_or(false);
            let data_dir = handle.path().app_data_dir().map_err(|e| e.to_string())?;

            // Age-based retention: move temp screenshots older than the retention window to trash.
            let _ = commands::prune_screenshots(&handle, &db);

            app.manage(db);
            app.manage(Mutex::new(hk.clone()));
            app.manage(Arc::new(notifications::NotifyCtl {
                dnd: AtomicBool::new(notif_dnd),
            }));

            // 2b. Real system metrics sampler (sysinfo + Windows power API).
            let metrics_cache: metrics::MetricsCache = Arc::new(Mutex::new(None));
            app.manage(metrics_cache.clone());
            let metrics_ctl = Arc::new(metrics::MetricsCtl {
                enabled: AtomicBool::new(sys_enabled),
            });
            app.manage(metrics_ctl.clone());
            metrics::spawn(handle.clone(), metrics_cache, metrics_ctl);

            // 2c. Clipboard history monitor (local-only; off until module enabled; pause-able).
            //     Screenshots are handled by Screen Tools reading the OS Screenshots folder directly.
            let ctl = Arc::new(clipboard::ClipboardCtl {
                enabled: AtomicBool::new(clip_enabled),
                paused: AtomicBool::new(clip_paused),
            });
            app.manage(ctl.clone());
            clipboard::spawn(
                handle.clone(),
                data_dir.join("nexora.db"),
                data_dir.join("clipboard"),
                ctl,
            );

            // Startup self-test → writes <app_data>/selftest.log. Debug builds only (not shipped).
            #[cfg(debug_assertions)]
            crate::core::selftest::run(handle.clone(), data_dir.join("nexora.db"), data_dir.clone());

            // 2d. Music player thread (rodio output + souvlaki SMTC provider).
            let (mtx, mrx) = channel::<music::MusicCmd>();
            // SMTC media-key events are pushed back into the same command channel.
            let event_tx = mtx.clone();
            let mstate = Arc::new(Mutex::new(music::MusicState::default()));
            app.manage(Arc::new(music::MusicCtl { tx: mtx, state: mstate.clone() }));

            let hwnd: Option<isize> = handle
                .get_webview_window("island")
                .and_then(|w| w.hwnd().ok())
                .map(|h| h.0 as isize);

            music::spawn(
                handle.clone(),
                mstate,
                mrx,
                event_tx,
                hwnd,
                data_dir.join("nexora.db"),
            );

            // 2e. Productivity controls (timer/pomodoro) + background ticker.
            let prod_ctl = Arc::new(productivity::ProdCtl {
                state: Arc::new(Mutex::new(productivity::ProdState::default())),
            });
            app.manage(prod_ctl.clone());
            productivity::spawn(handle.clone(), prod_ctl, data_dir.join("nexora.db"));

            // 3. Place the island at the top-center of the primary monitor.
            if let Some(island) = handle.get_webview_window("island") {
                window::position_island_top_center(&island);
                if start_minimized {
                    let _ = island.hide();
                }
            }

            // 3b. First-run guidance: open the Dashboard once so the welcome shows.
            if !first_run_done {
                window::open_dashboard_window(&handle);
            }

            // 4. Register global shortcuts from persisted state (best-effort; a taken
            //    combo is simply skipped and reported in logs, never crashes the app).
            if let Err(e) = hotkeys::apply(&handle, &hk) {
                eprintln!("[NEXORA] hotkey registration issue: {e}");
            }

            // 5. System tray with menu + click-to-toggle.
            build_tray(&handle)?;

            // 6. 1 Hz heartbeat so the Island shows a live clock without the
            //    frontend polling. Real time only — never a fake metric.
            let ticker = handle.clone();
            std::thread::spawn(move || loop {
                std::thread::sleep(Duration::from_secs(1));
                let _ = ticker.emit(bus::SYSTEM_TICK, tick_payload());
            });

            Ok(())
        })
        .on_window_event(|window, event| {
            // Keep the Dashboard alive: closing its X hides it (so ⧉/hotkey reopen is instant
            // and never shows a blank window from a destroy/recreate race).
            if window.label() == "dashboard" {
                if let tauri::WindowEvent::CloseRequested { api, .. } = event {
                    api.prevent_close();
                    let _ = window.hide();
                }
            }
        })
        .invoke_handler(tauri::generate_handler![
            commands::app_version,
            commands::system_info,
            commands::get_system_metrics,
            commands::get_settings,
            commands::set_setting,
            commands::get_app_flags,
            commands::set_app_flag,
            commands::list_modules,
            commands::set_module_enabled,
            commands::get_hotkeys,
            commands::set_hotkey,
            commands::open_dashboard,
            commands::toggle_island,
            commands::toggle_dashboard,
            commands::reposition_island,
            commands::island_resize,
            commands::reset_settings,
            commands::clear_data,
            commands::data_info,
            commands::qs_get_volume,
            commands::qs_set_volume,
            commands::qs_set_mute,
            commands::qs_get_devices,
            commands::open_settings_page,
            commands::clipboard_list,
            commands::clipboard_pin,
            commands::clipboard_delete,
            commands::clipboard_clear,
            commands::clipboard_image_data,
            commands::clipboard_copy,
            commands::clipboard_get_paused,
            commands::clipboard_set_paused,
            commands::shelf_add,
            commands::shelf_list,
            commands::shelf_remove,
            commands::shelf_clear,
            commands::shelf_set_group,
            commands::shelf_open,
            commands::shelf_reveal,
            commands::island_activity,
            commands::island_section,
            commands::island_snap,
            commands::music_scan,
            commands::music_state,
            commands::music_play_queue,
            commands::music_play_index,
            commands::music_play,
            commands::music_pause,
            commands::music_toggle,
            commands::music_next,
            commands::music_prev,
            commands::music_stop,
            commands::music_seek,
            commands::music_set_volume,
            commands::music_set_repeat,
            commands::music_artwork,
            commands::music_history,
            commands::music_favorites,
            commands::music_favorite_toggle,
            commands::music_is_favorite,
            commands::notifications_list,
            commands::notifications_unread,
            commands::notifications_mark_read,
            commands::notifications_mark_all_read,
            commands::notifications_dismiss,
            commands::notifications_clear,
            commands::notifications_dnd_get,
            commands::notifications_dnd_set,
            commands::hardware_summary,
            commands::prod_state,
            commands::timer_start,
            commands::timer_pause,
            commands::timer_resume,
            commands::timer_stop,
            commands::pomodoro_start,
            commands::pomodoro_pause,
            commands::pomodoro_reset,
            commands::pomodoro_set,
            commands::notes_list,
            commands::notes_add,
            commands::notes_update,
            commands::notes_pin,
            commands::notes_delete,
            commands::tasks_list,
            commands::tasks_add,
            commands::tasks_toggle,
            commands::tasks_delete,
            commands::reminders_list,
            commands::reminders_add,
            commands::reminders_complete,
            commands::reminders_delete,
            commands::st_list,
            commands::st_screenshots_dir,
            commands::st_image,
            commands::st_thumb,
            commands::st_trash,
            commands::st_import,
            commands::st_get_retention_days,
            commands::st_set_retention_days,
            commands::open_dashboard_tab,
        ])
        .run(tauri::generate_context!())
        .expect("error while running NEXORA");
}

// ---- Tray -----------------------------------------------------------------

fn build_tray(app: &AppHandle) -> Result<(), Box<dyn std::error::Error>> {
    let open = MenuItem::with_id(app, "open_dashboard", "Open Dashboard", true, None::<&str>)?;
    let toggle = MenuItem::with_id(app, "toggle_island", "Toggle Island", true, None::<&str>)?;
    let quit = MenuItem::with_id(app, "quit", "Quit NEXORA", true, None::<&str>)?;
    let menu = Menu::with_items(app, &[&open, &toggle, &quit])?;

    let mut builder = TrayIconBuilder::with_id("nexora-tray")
        .menu(&menu)
        .show_menu_on_left_click(false)
        .tooltip("NEXORA")
        .on_menu_event(|app, event| match event.id.as_ref() {
            "open_dashboard" => window::open_dashboard_window(app),
            "toggle_island" => window::toggle_island(app),
            "quit" => app.exit(0),
            _ => {}
        })
        .on_tray_icon_event(|tray, event| {
            if let TrayIconEvent::Click {
                button: MouseButton::Left,
                button_state: MouseButtonState::Up,
                ..
            } = event
            {
                window::toggle_island(tray.app_handle());
            }
        });

    // Use the bundled app icon if present; otherwise Tauri falls back to a default.
    if let Some(icon) = app.default_window_icon().cloned() {
        builder = builder.icon(icon);
    }

    builder.build(app)?;
    Ok(())
}

// ---- Heartbeat ------------------------------------------------------------

fn tick_payload() -> serde_json::Value {
    serde_json::json!({ "nowUnixMs": now_unix_ms() })
}

pub(crate) fn now_unix_ms() -> u64 {
    std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .map(|d| d.as_millis() as u64)
        .unwrap_or(0)
}

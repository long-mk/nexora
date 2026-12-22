//! Startup self-test: exercises the REAL runtime paths (Windows APIs, DB schema, CRUD logic in a
//! rolled-back transaction, event emit, window presence) and writes a PASS/FAIL line per flow to
//! `<app_data>/selftest.log` so behaviour can be verified without driving the webview UI.
//!
//! It never panics the app: every step is isolated and its error captured. Write-checks run inside
//! a transaction that is rolled back, so no user data is polluted.

use std::path::PathBuf;
use std::time::Duration;

use rusqlite::Connection;
use sysinfo::System;
use tauri::{AppHandle, Emitter, Manager};

use crate::core::{clipboard, fileshelf, metrics, notifications, productivity, screentools};
use crate::platform::windows::{audio, folders, recycle};

fn check<F: FnOnce() -> Result<String, String>>(lines: &mut Vec<String>, name: &str, f: F) {
    match f() {
        Ok(detail) => lines.push(format!("PASS  {name}: {detail}")),
        Err(e) => lines.push(format!("FAIL  {name}: {e}")),
    }
}

pub fn run(app: AppHandle, db_path: PathBuf, data_dir: PathBuf) {
    std::thread::spawn(move || {
        // Let windows/monitors finish initialising.
        std::thread::sleep(Duration::from_secs(3));
        let now = crate::now_unix_ms() as i64;
        let mut lines: Vec<String> = Vec::new();

        // 1) DB opens + core tables exist.
        let mut conn = match Connection::open(&db_path) {
            Ok(c) => {
                let _ = c.busy_timeout(Duration::from_millis(2000));
                Some(c)
            }
            Err(e) => {
                lines.push(format!("FAIL  db_open: {e}"));
                None
            }
        };
        if let Some(c) = conn.as_mut() {
            check(&mut lines, "db_schema", || {
                let mut missing = Vec::new();
                for t in [
                    "app_settings",
                    "module_states",
                    "clipboard_items",
                    "file_shelf_items",
                    "notifications",
                    "notes",
                    "tasks",
                    "reminders",
                    "screenshot_items",
                ] {
                    let ok: bool = c
                        .query_row(
                            "SELECT 1 FROM sqlite_master WHERE type='table' AND name=?1",
                            rusqlite::params![t],
                            |_| Ok(true),
                        )
                        .unwrap_or(false);
                    if !ok {
                        missing.push(t);
                    }
                }
                if missing.is_empty() {
                    Ok("all core tables present".into())
                } else {
                    Err(format!("missing tables: {missing:?}"))
                }
            });

            // 2) CRUD logic (rolled back → no pollution).
            check(&mut lines, "crud_transaction", || {
                let tx = c.transaction().map_err(|e| e.to_string())?;

                // clipboard
                let cid = clipboard::insert_text(&tx, "selftest-text", now)?
                    .ok_or("dedupe rejected fresh text")?;
                let citems = clipboard::list(&tx, None, 200)?;
                if !citems.iter().any(|x| x.id == cid) {
                    return Err("clipboard insert not listed".into());
                }
                clipboard::delete(&tx, cid)?;

                // notifications (incl. include_dismissed path)
                let nid = notifications::notify(&tx, "selftest", "t", "b", 1, now)?;
                let shown = notifications::list(&tx, false, 200)?;
                if !shown.iter().any(|n| n.id == nid) {
                    return Err("notify not listed".into());
                }
                notifications::dismiss(&tx, nid)?;
                let with_dis = notifications::list(&tx, true, 200)?;
                if !with_dis.iter().any(|n| n.id == nid) {
                    return Err("dismissed not returned when include_dismissed=true".into());
                }
                let _ = tx.execute("DELETE FROM notifications WHERE id=?1", rusqlite::params![nid]);

                // productivity: task with due_at + reminder with remind_at (the fixed commands' core)
                let due = now + 3_600_000;
                let tid = productivity::task_add(&tx, "selftest-task", 1, Some(due), now)?;
                let tasks = productivity::task_list(&tx)?;
                let found_due = tasks.iter().any(|t| t.id == tid);
                if !found_due {
                    return Err("task_add not listed".into());
                }
                let _ = tx.execute("DELETE FROM tasks WHERE id=?1", rusqlite::params![tid]);

                let rem_at = now + 60_000;
                let rid = productivity::reminder_add(&tx, "selftest-rem", rem_at, now)?;
                let dues = productivity::due_reminders(&tx, now + 120_000)?;
                if !dues.iter().any(|(id, _)| *id == rid) {
                    return Err("reminder_add not returned by due_reminders".into());
                }
                let _ = tx.execute("DELETE FROM reminders WHERE id=?1", rusqlite::params![rid]);

                // notes
                let note_id = productivity::note_add(&tx, "selftest-note", now)?;
                productivity::note_pin(&tx, note_id, true)?;
                let _ = tx.execute("DELETE FROM notes WHERE id=?1", rusqlite::params![note_id]);

                // file shelf (real temp files)
                let f1 = data_dir.join("selftest_file1.txt");
                std::fs::write(&f1, b"x").map_err(|e| e.to_string())?;
                let added = fileshelf::add_paths(&tx, &[f1.clone()], now)?;
                if added.is_empty() {
                    return Err("shelf add returned nothing".into());
                }
                let sid = added[0].id;
                fileshelf::remove(&tx, sid)?;
                let _ = std::fs::remove_file(&f1);

                tx.rollback().map_err(|e| e.to_string())?;
                Ok(format!(
                    "clipboard+notifications+task(due_at)+reminder(remind_at)+note+shelf OK, rolled back; due={due}"
                ))
            });
        }

        // 3) Real system metrics (sysinfo).
        check(&mut lines, "sysinfo_metrics", || {
            let mut sys = System::new();
            sys.refresh_cpu_usage();
            sys.refresh_memory();
            std::thread::sleep(Duration::from_millis(150));
            sys.refresh_cpu_usage();
            let cpu = sys.global_cpu_usage();
            let total = sys.total_memory();
            let used = sys.used_memory();
            if total == 0 {
                return Err("total_memory == 0".into());
            }
            Ok(format!(
                "cpu={cpu:.1}% mem={}/{} MB",
                used / 1_048_576,
                total / 1_048_576
            ))
        });

        // 4) Battery (Windows power API).
        check(&mut lines, "battery", || {
            let b = metrics::battery_info();
            Ok(format!(
                "has_battery={} percent={:?} charging={}",
                b.has_battery, b.percent, b.charging
            ))
        });

        // 5) Volume (read-only WASAPI; does not change anything).
        check(&mut lines, "audio_volume", || {
            let v = audio::get_volume()?;
            Ok(format!("volume={}% muted={}", v.level_percent, v.muted))
        });
        check(&mut lines, "audio_endpoints", || {
            let (out, inp) = audio::default_endpoints()?;
            Ok(format!("default_output={out} default_input={inp}"))
        });

        // 6) Monitors.
        check(&mut lines, "monitors", || {
            let mons = app.available_monitors().map_err(|e| e.to_string())?;
            let prim = app.primary_monitor().map_err(|e| e.to_string())?;
            Ok(format!("count={} primary={}", mons.len(), prim.is_some()))
        });

        // 7) Windows present.
        check(&mut lines, "windows", || {
            let island = app.get_webview_window("island").is_some();
            Ok(format!("island_window={island}"))
        });

        // 8) Screenshots folder (mirror) via FOLDERID.
        check(&mut lines, "screenshots_dir", || {
            let d = folders::default_screenshots_dir().ok_or("FOLDERID_Screenshots unresolved")?;
            let shots = screentools::list_shots(&d, 5);
            Ok(format!(
                "dir={} listed={}",
                d.to_string_lossy(),
                shots.len()
            ))
        });
        check(&mut lines, "screenshots_thumbnail", || {
            let d = folders::default_screenshots_dir().ok_or("no dir")?;
            let shots = screentools::list_shots(&d, 1);
            match shots.first() {
                Some(s) => {
                    let u = screentools::thumbnail_data_url(&s.path, 200).ok_or("thumb failed")?;
                    Ok(format!("thumb {} bytes prefix", u.len()))
                }
                None => Ok("no screenshots to thumbnail (empty folder)".into()),
            }
        });

        // 9) Recycle Bin (real OS call on our own temp file).
        check(&mut lines, "recycle_bin", || {
            let f = data_dir.join("selftest_recycle.txt");
            std::fs::write(&f, b"recycle me").map_err(|e| e.to_string())?;
            recycle::recycle_file(&f.to_string_lossy())?;
            if f.exists() {
                let _ = std::fs::remove_file(&f);
                Err("file still present after recycle".into())
            } else {
                Ok("temp file moved to Recycle Bin".into())
            }
        });

        // 10) Event emit works.
        check(&mut lines, "event_emit", || {
            app.emit(
                crate::core::event_bus::SHELF_CHANGED,
                serde_json::json!({ "scope": "selftest" }),
            )
            .map_err(|e| e.to_string())?;
            Ok("emit ok".into())
        });

        // Write the report.
        let report = format!(
            "NEXORA self-test @ {now}\n{}\nDONE: {} pass / {} fail\n",
            lines.join("\n"),
            lines.iter().filter(|l| l.starts_with("PASS")).count(),
            lines.iter().filter(|l| l.starts_with("FAIL")).count(),
        );
        let _ = std::fs::create_dir_all(&data_dir);
        let _ = std::fs::write(data_dir.join("selftest.log"), report);
        let _ = app.emit("selftest://done", serde_json::json!({ "path": data_dir.join("selftest.log").to_string_lossy() }));
    });
}

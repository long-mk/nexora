//! SQLite-backed core for the WPF migration, exposed to C# through a single JSON RPC
//! (`nexora_call(op, json) -> json`). Keeps the "core in Rust" principle: all data logic lives
//! here; the UI just sends an op + args and parses JSON. Mirrors the Tauri app's schema.

use std::sync::Mutex;
use std::time::Duration;

use rusqlite::{params, Connection};
use serde_json::{json, Value};

pub static DB: Mutex<Option<Connection>> = Mutex::new(None);

pub fn init(path: &str) -> Result<(), String> {
    let mut g = DB.lock().map_err(|_| "db poisoned")?;
    if g.is_some() {
        return Ok(());
    }
    let conn = Connection::open(path).map_err(|e| e.to_string())?;
    let _ = conn.busy_timeout(Duration::from_millis(2000));
    migrate(&conn)?;
    *g = Some(conn);
    Ok(())
}

fn migrate(conn: &Connection) -> Result<(), String> {
    conn.execute_batch(
        "CREATE TABLE IF NOT EXISTS app_settings(key TEXT PRIMARY KEY, value TEXT NOT NULL);
         CREATE TABLE IF NOT EXISTS module_states(id TEXT PRIMARY KEY, enabled INTEGER NOT NULL DEFAULT 0);
         CREATE TABLE IF NOT EXISTS notifications(
             id INTEGER PRIMARY KEY AUTOINCREMENT, source TEXT, title TEXT, body TEXT,
             priority INTEGER NOT NULL DEFAULT 1, created_at INTEGER NOT NULL,
             read INTEGER NOT NULL DEFAULT 0, dismissed INTEGER NOT NULL DEFAULT 0);
         CREATE TABLE IF NOT EXISTS notes(
             id INTEGER PRIMARY KEY AUTOINCREMENT, body TEXT NOT NULL,
             pinned INTEGER NOT NULL DEFAULT 0, created_at INTEGER NOT NULL);
         CREATE TABLE IF NOT EXISTS tasks(
             id INTEGER PRIMARY KEY AUTOINCREMENT, title TEXT NOT NULL,
             done INTEGER NOT NULL DEFAULT 0, priority INTEGER NOT NULL DEFAULT 1,
             due_at INTEGER, created_at INTEGER NOT NULL);
         CREATE TABLE IF NOT EXISTS reminders(
             id INTEGER PRIMARY KEY AUTOINCREMENT, body TEXT NOT NULL,
             remind_at INTEGER NOT NULL, done INTEGER NOT NULL DEFAULT 0,
             notified INTEGER NOT NULL DEFAULT 0, created_at INTEGER NOT NULL);
         CREATE TABLE IF NOT EXISTS clipboard_items(
             id INTEGER PRIMARY KEY AUTOINCREMENT, kind TEXT NOT NULL DEFAULT 'text',
             content TEXT NOT NULL, pinned INTEGER NOT NULL DEFAULT 0, created_at INTEGER NOT NULL);
         CREATE TABLE IF NOT EXISTS screenshots(
             id INTEGER PRIMARY KEY AUTOINCREMENT, path TEXT NOT NULL, created_at INTEGER NOT NULL);
         CREATE TABLE IF NOT EXISTS shelf_items(
             id INTEGER PRIMARY KEY AUTOINCREMENT, path TEXT NOT NULL UNIQUE,
             name TEXT NOT NULL, added_at INTEGER NOT NULL);
         CREATE TABLE IF NOT EXISTS music_fav(
             path TEXT PRIMARY KEY, added_at INTEGER NOT NULL);
         CREATE TABLE IF NOT EXISTS music_history(
             id INTEGER PRIMARY KEY AUTOINCREMENT, path TEXT NOT NULL, played_at INTEGER NOT NULL);
         CREATE TABLE IF NOT EXISTS app_flags(
             key TEXT PRIMARY KEY, value TEXT NOT NULL);",
    )
    .map_err(|e| format!("migrate: {e}"))?;
    // Best-effort upgrade for DBs created before the reminders.notified column existed.
    let _ = conn.execute("ALTER TABLE reminders ADD COLUMN notified INTEGER NOT NULL DEFAULT 0", []);
    let _ = conn.execute("ALTER TABLE shelf_items ADD COLUMN grp TEXT NOT NULL DEFAULT ''", []);
    seed_modules(conn);
    Ok(())
}

const MODULES: &[(&str, &str, i32, bool)] = &[
    ("core", "Core", 1, true),
    ("settings", "Settings", 1, true),
    ("system", "System", 2, true),
    ("quick-settings", "Quick Settings", 2, false),
    ("music", "Music", 3, true),
    ("notifications", "Notifications", 4, false),
    ("hardware-hud", "Hardware HUD", 4, false),
    ("clipboard", "Clipboard", 5, false),
    ("file-shelf", "File Shelf", 5, true),
    ("productivity", "Productivity", 6, false),
    ("screen-tools", "Screen Tools", 6, false),
];

fn seed_modules(conn: &Connection) {
    for (id, _, _, def) in MODULES {
        let _ = conn.execute(
            "INSERT OR IGNORE INTO module_states(id, enabled) VALUES (?1, ?2)",
            params![id, *def as i64],
        );
    }
}

fn now_ms() -> i64 {
    std::time::SystemTime::now()
        .duration_since(std::time::UNIX_EPOCH)
        .map(|d| d.as_millis() as i64)
        .unwrap_or(0)
}

/// Dispatch a named operation. Returns a JSON value or an error string.
pub fn call(op: &str, arg: &Value) -> Result<Value, String> {
    let g = DB.lock().map_err(|_| "db poisoned")?;
    let conn = g.as_ref().ok_or("db not initialized")?;
    match op {
        "settings.get" => {
            let mut out = serde_json::Map::new();
            let mut st = conn
                .prepare("SELECT key, value FROM app_settings")
                .map_err(|e| e.to_string())?;
            let rows = st
                .query_map([], |r| Ok((r.get::<_, String>(0)?, r.get::<_, String>(1)?)))
                .map_err(|e| e.to_string())?;
            for r in rows.flatten() {
                out.insert(r.0, json!(r.1));
            }
            Ok(Value::Object(out))
        }
        "settings.set" => {
            let key = arg["key"].as_str().ok_or("key required")?;
            let value = arg["value"].as_str().ok_or("value required")?;
            conn.execute(
                "INSERT INTO app_settings(key, value) VALUES (?1, ?2) ON CONFLICT(key) DO UPDATE SET value=?2",
                params![key, value],
            )
            .map_err(|e| e.to_string())?;
            Ok(json!({ "ok": true }))
        }
        "modules.list" => {
            let mut arr = Vec::new();
            for (id, name, phase, def) in MODULES {
                let enabled: i64 = conn
                    .query_row(
                        "SELECT enabled FROM module_states WHERE id = ?1",
                        params![id],
                        |r| r.get(0),
                    )
                    .unwrap_or(*def as i64);
                arr.push(json!({ "id": id, "name": name, "phase": phase, "defaultEnabled": def, "enabled": enabled != 0 }));
            }
            Ok(Value::Array(arr))
        }
        "modules.set" => {
            let id = arg["id"].as_str().ok_or("id required")?;
            let en = arg["enabled"].as_bool().unwrap_or(false);
            conn.execute(
                "INSERT INTO module_states(id, enabled) VALUES (?1, ?2) ON CONFLICT(id) DO UPDATE SET enabled=?2",
                params![id, en as i64],
            )
            .map_err(|e| e.to_string())?;
            Ok(json!({ "ok": true }))
        }
        "notifications.list" => {
            let inc = arg["includeDismissed"].as_bool().unwrap_or(false);
            let sql = if inc {
                "SELECT id, source, title, body, priority, created_at, read, dismissed FROM notifications ORDER BY id DESC LIMIT 200"
            } else {
                "SELECT id, source, title, body, priority, created_at, read, dismissed FROM notifications WHERE dismissed = 0 ORDER BY id DESC LIMIT 200"
            };
            let mut st = conn.prepare(sql).map_err(|e| e.to_string())?;
            let rows = st
                .query_map([], |r| {
                    Ok(json!({
                        "id": r.get::<_, i64>(0)?, "source": r.get::<_, Option<String>>(1)?,
                        "title": r.get::<_, String>(2)?, "body": r.get::<_, Option<String>>(3)?,
                        "priority": r.get::<_, i64>(4)?, "createdAt": r.get::<_, i64>(5)?,
                        "read": r.get::<_, i64>(6)? != 0, "dismissed": r.get::<_, i64>(7)? != 0,
                    }))
                })
                .map_err(|e| e.to_string())?;
            Ok(Value::Array(rows.flatten().collect()))
        }
        "notifications.add" => {
            let title = arg["title"].as_str().unwrap_or("");
            let body = arg["body"].as_str().unwrap_or("");
            let source = arg["source"].as_str().unwrap_or("app");
            let prio = arg["priority"].as_i64().unwrap_or(1);
            conn.execute(
                "INSERT INTO notifications(source, title, body, priority, created_at, read, dismissed) VALUES (?1,?2,?3,?4,?5,0,0)",
                params![source, title, body, prio, now_ms()],
            )
            .map_err(|e| e.to_string())?;
            Ok(json!({ "id": conn.last_insert_rowid() }))
        }
        "notifications.dismiss" => {
            let id = arg["id"].as_i64().ok_or("id required")?;
            conn.execute("UPDATE notifications SET dismissed = 1 WHERE id = ?1", params![id])
                .map_err(|e| e.to_string())?;
            Ok(json!({ "ok": true }))
        }
        "notifications.readAll" => {
            conn.execute("UPDATE notifications SET read = 1 WHERE dismissed = 0", [])
                .map_err(|e| e.to_string())?;
            Ok(json!({ "ok": true }))
        }
        "notifications.unread" => {
            let n: i64 = conn
                .query_row("SELECT COUNT(*) FROM notifications WHERE read = 0 AND dismissed = 0", [], |r| r.get(0))
                .map_err(|e| e.to_string())?;
            Ok(json!(n))
        }
        "tasks.list" => {
            let mut st = conn
                .prepare("SELECT id, title, done, priority, due_at FROM tasks ORDER BY done ASC, id DESC")
                .map_err(|e| e.to_string())?;
            let rows = st
                .query_map([], |r| {
                    Ok(json!({
                        "id": r.get::<_, i64>(0)?, "title": r.get::<_, String>(1)?,
                        "done": r.get::<_, i64>(2)? != 0, "priority": r.get::<_, i64>(3)?,
                        "dueAt": r.get::<_, Option<i64>>(4)?,
                    }))
                })
                .map_err(|e| e.to_string())?;
            Ok(Value::Array(rows.flatten().collect()))
        }
        "tasks.add" => {
            let title = arg["title"].as_str().ok_or("title required")?;
            if title.trim().is_empty() {
                return Err("title trống".into());
            }
            let prio = arg["priority"].as_i64().unwrap_or(1);
            conn.execute(
                "INSERT INTO tasks(title, done, priority, due_at, created_at) VALUES (?1,0,?2,NULL,?3)",
                params![title, prio, now_ms()],
            )
            .map_err(|e| e.to_string())?;
            Ok(json!({ "id": conn.last_insert_rowid() }))
        }
        "tasks.toggle" => {
            let id = arg["id"].as_i64().ok_or("id required")?;
            conn.execute("UPDATE tasks SET done = 1 - done WHERE id = ?1", params![id])
                .map_err(|e| e.to_string())?;
            Ok(json!({ "ok": true }))
        }
        "tasks.delete" => {
            let id = arg["id"].as_i64().ok_or("id required")?;
            conn.execute("DELETE FROM tasks WHERE id = ?1", params![id])
                .map_err(|e| e.to_string())?;
            Ok(json!({ "ok": true }))
        }
        "notes.list" => {
            let mut st = conn
                .prepare("SELECT id, body, pinned, created_at FROM notes ORDER BY pinned DESC, id DESC")
                .map_err(|e| e.to_string())?;
            let rows = st
                .query_map([], |r| {
                    Ok(json!({
                        "id": r.get::<_, i64>(0)?, "body": r.get::<_, String>(1)?,
                        "pinned": r.get::<_, i64>(2)? != 0, "createdAt": r.get::<_, i64>(3)?,
                    }))
                })
                .map_err(|e| e.to_string())?;
            Ok(Value::Array(rows.flatten().collect()))
        }
        "notes.add" => {
            let body = arg["body"].as_str().ok_or("body required")?;
            if body.trim().is_empty() {
                return Err("body trống".into());
            }
            conn.execute(
                "INSERT INTO notes(body, pinned, created_at) VALUES (?1,0,?2)",
                params![body, now_ms()],
            )
            .map_err(|e| e.to_string())?;
            Ok(json!({ "id": conn.last_insert_rowid() }))
        }
        "notes.delete" => {
            let id = arg["id"].as_i64().ok_or("id required")?;
            conn.execute("DELETE FROM notes WHERE id = ?1", params![id])
                .map_err(|e| e.to_string())?;
            Ok(json!({ "ok": true }))
        }
        "reminders.list" => {
            let mut st = conn
                .prepare("SELECT id, body, remind_at, done FROM reminders ORDER BY done ASC, remind_at ASC")
                .map_err(|e| e.to_string())?;
            let rows = st
                .query_map([], |r| {
                    Ok(json!({
                        "id": r.get::<_, i64>(0)?, "body": r.get::<_, String>(1)?,
                        "remindAt": r.get::<_, i64>(2)?, "done": r.get::<_, i64>(3)? != 0,
                    }))
                })
                .map_err(|e| e.to_string())?;
            Ok(Value::Array(rows.flatten().collect()))
        }
        "reminders.add" => {
            let body = arg["body"].as_str().ok_or("body required")?;
            let at = arg["remindAt"].as_i64().ok_or("remindAt required")?;
            if body.trim().is_empty() {
                return Err("body trống".into());
            }
            conn.execute(
                "INSERT INTO reminders(body, remind_at, done, created_at) VALUES (?1,?2,0,?3)",
                params![body, at, now_ms()],
            )
            .map_err(|e| e.to_string())?;
            Ok(json!({ "id": conn.last_insert_rowid() }))
        }
        "reminders.delete" => {
            let id = arg["id"].as_i64().ok_or("id required")?;
            conn.execute("DELETE FROM reminders WHERE id = ?1", params![id])
                .map_err(|e| e.to_string())?;
            Ok(json!({ "ok": true }))
        }
        "reminders.due" => {
            let now = now_ms();
            let mut st = conn
                .prepare("SELECT id, body, remind_at FROM reminders WHERE done = 0 AND notified = 0 AND remind_at <= ?1 ORDER BY remind_at ASC")
                .map_err(|e| e.to_string())?;
            let rows = st
                .query_map(params![now], |r| {
                    Ok(json!({
                        "id": r.get::<_, i64>(0)?, "body": r.get::<_, String>(1)?,
                        "remindAt": r.get::<_, i64>(2)?,
                    }))
                })
                .map_err(|e| e.to_string())?;
            Ok(Value::Array(rows.flatten().collect()))
        }
        "reminders.markNotified" => {
            let id = arg["id"].as_i64().ok_or("id required")?;
            conn.execute("UPDATE reminders SET notified = 1 WHERE id = ?1", params![id])
                .map_err(|e| e.to_string())?;
            Ok(json!({ "ok": true }))
        }
        "clipboard.trim" => {
            let keep = arg["keep"].as_i64().unwrap_or(200).max(0);
            conn.execute(
                "DELETE FROM clipboard_items WHERE pinned = 0 AND id NOT IN (SELECT id FROM clipboard_items WHERE pinned = 0 ORDER BY id DESC LIMIT ?1)",
                params![keep],
            )
            .map_err(|e| e.to_string())?;
            Ok(json!({ "ok": true }))
        }
        "notifications.markRead" => {
            let id = arg["id"].as_i64().ok_or("id required")?;
            conn.execute("UPDATE notifications SET read = 1 WHERE id = ?1", params![id])
                .map_err(|e| e.to_string())?;
            Ok(json!({ "ok": true }))
        }
        "notifications.clear" => {
            conn.execute("DELETE FROM notifications", []).map_err(|e| e.to_string())?;
            Ok(json!({ "ok": true }))
        }
        "notes.update" => {
            let id = arg["id"].as_i64().ok_or("id required")?;
            let body = arg["body"].as_str().ok_or("body required")?;
            if body.trim().is_empty() {
                return Err("body trống".into());
            }
            conn.execute("UPDATE notes SET body = ?2 WHERE id = ?1", params![id, body])
                .map_err(|e| e.to_string())?;
            Ok(json!({ "ok": true }))
        }
        "notes.pin" => {
            let id = arg["id"].as_i64().ok_or("id required")?;
            conn.execute("UPDATE notes SET pinned = 1 - pinned WHERE id = ?1", params![id])
                .map_err(|e| e.to_string())?;
            Ok(json!({ "ok": true }))
        }
        "reminders.complete" => {
            let id = arg["id"].as_i64().ok_or("id required")?;
            conn.execute("UPDATE reminders SET done = 1 - done WHERE id = ?1", params![id])
                .map_err(|e| e.to_string())?;
            Ok(json!({ "ok": true }))
        }
        "data.info" => {
            let count = |t: &str| -> i64 {
                conn.query_row(&format!("SELECT COUNT(*) FROM {t}"), [], |r| r.get(0)).unwrap_or(0)
            };
            let pages: i64 = conn.query_row("PRAGMA page_count", [], |r| r.get(0)).unwrap_or(0);
            let page_size: i64 = conn.query_row("PRAGMA page_size", [], |r| r.get(0)).unwrap_or(0);
            Ok(json!({
                "notifications": count("notifications"), "notes": count("notes"),
                "tasks": count("tasks"), "reminders": count("reminders"),
                "clipboard": count("clipboard_items"), "screenshots": count("screenshots"),
                "shelf": count("shelf_items"), "dbBytes": pages * page_size,
            }))
        }
        "data.clear" => {
            for t in ["notifications", "notes", "tasks", "reminders", "clipboard_items", "screenshots", "shelf_items"] {
                conn.execute(&format!("DELETE FROM {t}"), []).map_err(|e| format!("{t}: {e}"))?;
            }
            Ok(json!({ "ok": true }))
        }
        "clipboard.add" => {
            let content = arg["content"].as_str().ok_or("content required")?;
            if content.trim().is_empty() {
                return Err("content trống".into());
            }
            let kind = arg["kind"].as_str().unwrap_or("text");
            // Dedupe: if the newest unpinned item has identical content, refresh its timestamp only.
            let last: Option<String> = conn
                .query_row(
                    "SELECT content FROM clipboard_items WHERE pinned = 0 ORDER BY id DESC LIMIT 1",
                    [],
                    |r| r.get(0),
                )
                .ok();
            if last.as_deref() == Some(content) {
                conn.execute("UPDATE clipboard_items SET created_at = ?1 WHERE content = ?2 AND pinned = 0",
                    params![now_ms(), content]).map_err(|e| e.to_string())?;
                return Ok(json!({ "deduped": true }));
            }
            conn.execute(
                "INSERT INTO clipboard_items(kind, content, pinned, created_at) VALUES (?1,?2,0,?3)",
                params![kind, content, now_ms()],
            )
            .map_err(|e| e.to_string())?;
            // Trim history to the 200 newest unpinned rows.
            conn.execute(
                "DELETE FROM clipboard_items WHERE pinned = 0 AND id NOT IN (SELECT id FROM clipboard_items WHERE pinned = 0 ORDER BY id DESC LIMIT 200)",
                [],
            )
            .map_err(|e| e.to_string())?;
            Ok(json!({ "id": conn.last_insert_rowid() }))
        }
        "clipboard.list" => {
            let q = arg["query"].as_str().unwrap_or("").trim().to_string();
            let mut arr = Vec::new();
            let sql = if q.is_empty() {
                "SELECT id, kind, content, pinned, created_at FROM clipboard_items ORDER BY pinned DESC, id DESC LIMIT 200".to_string()
            } else {
                "SELECT id, kind, content, pinned, created_at FROM clipboard_items WHERE content LIKE ?1 ORDER BY pinned DESC, id DESC LIMIT 200".to_string()
            };
            let mut st = conn.prepare(&sql).map_err(|e| e.to_string())?;
            let pattern = format!("%{q}%");
            let rows = if q.is_empty() {
                st.query_map([], map_clip).map_err(|e| e.to_string())?
            } else {
                st.query_map(params![pattern], map_clip).map_err(|e| e.to_string())?
            };
            for r in rows.flatten() {
                arr.push(r);
            }
            Ok(Value::Array(arr))
        }
        "clipboard.pin" => {
            let id = arg["id"].as_i64().ok_or("id required")?;
            conn.execute("UPDATE clipboard_items SET pinned = 1 - pinned WHERE id = ?1", params![id])
                .map_err(|e| e.to_string())?;
            Ok(json!({ "ok": true }))
        }
        "clipboard.delete" => {
            let id = arg["id"].as_i64().ok_or("id required")?;
            conn.execute("DELETE FROM clipboard_items WHERE id = ?1", params![id])
                .map_err(|e| e.to_string())?;
            Ok(json!({ "ok": true }))
        }
        "clipboard.clear" => {
            conn.execute("DELETE FROM clipboard_items WHERE pinned = 0", [])
                .map_err(|e| e.to_string())?;
            Ok(json!({ "ok": true }))
        }
        "screenshots.add" => {
            let path = arg["path"].as_str().ok_or("path required")?;
            if path.trim().is_empty() {
                return Err("path trống".into());
            }
            conn.execute(
                "INSERT INTO screenshots(path, created_at) VALUES (?1,?2)",
                params![path, now_ms()],
            )
            .map_err(|e| e.to_string())?;
            Ok(json!({ "id": conn.last_insert_rowid() }))
        }
        "screenshots.list" => {
            let mut st = conn
                .prepare("SELECT id, path, created_at FROM screenshots ORDER BY id DESC LIMIT 200")
                .map_err(|e| e.to_string())?;
            let rows = st
                .query_map([], |r| {
                    Ok(json!({
                        "id": r.get::<_, i64>(0)?, "path": r.get::<_, String>(1)?,
                        "createdAt": r.get::<_, i64>(2)?,
                    }))
                })
                .map_err(|e| e.to_string())?;
            Ok(Value::Array(rows.flatten().collect()))
        }
        "screenshots.delete" => {
            let id = arg["id"].as_i64().ok_or("id required")?;
            conn.execute("DELETE FROM screenshots WHERE id = ?1", params![id])
                .map_err(|e| e.to_string())?;
            Ok(json!({ "ok": true }))
        }
        "screenshots.clear" => {
            conn.execute("DELETE FROM screenshots", []).map_err(|e| e.to_string())?;
            Ok(json!({ "ok": true }))
        }
        "shelf.add" => {
            let path = arg["path"].as_str().ok_or("path required")?;
            if path.trim().is_empty() {
                return Err("path trống".into());
            }
            let name = arg["name"]
                .as_str()
                .map(|s| s.to_string())
                .unwrap_or_else(|| {
                    std::path::Path::new(path)
                        .file_name()
                        .map(|s| s.to_string_lossy().to_string())
                        .unwrap_or_else(|| path.to_string())
                });
            let grp = arg["grp"].as_str().unwrap_or("").to_string();
            conn.execute(
                "INSERT INTO shelf_items(path, name, grp, added_at) VALUES (?1,?2,?3,?4) ON CONFLICT(path) DO UPDATE SET name=?2, grp=?3, added_at=?4",
                params![path, name, grp, now_ms()],
            )
            .map_err(|e| e.to_string())?;
            Ok(json!({ "id": conn.last_insert_rowid() }))
        }
        "shelf.list" => {
            let mut st = conn
                .prepare("SELECT id, path, name, added_at, grp FROM shelf_items ORDER BY grp ASC, added_at DESC LIMIT 200")
                .map_err(|e| e.to_string())?;
            let rows = st
                .query_map([], |r| {
                    Ok((
                        r.get::<_, i64>(0)?,
                        r.get::<_, String>(1)?,
                        r.get::<_, String>(2)?,
                        r.get::<_, i64>(3)?,
                        r.get::<_, String>(4)?,
                    ))
                })
                .map_err(|e| e.to_string())?;
            let mut arr = Vec::new();
            for r in rows.flatten() {
                let md = std::fs::metadata(&r.1).ok();
                arr.push(json!({
                    "id": r.0, "path": r.1, "name": r.2, "addedAt": r.3, "grp": r.4,
                    "exists": md.is_some(),
                    "size": md.as_ref().map(|m| m.len()).unwrap_or(0),
                    "isDir": md.as_ref().map(|m| m.is_dir()).unwrap_or(false),
                }));
            }
            Ok(Value::Array(arr))
        }
        "shelf.setGroup" => {
            let id = arg["id"].as_i64().ok_or("id required")?;
            let grp = arg["grp"].as_str().unwrap_or("").to_string();
            conn.execute("UPDATE shelf_items SET grp = ?2 WHERE id = ?1", params![id, grp])
                .map_err(|e| e.to_string())?;
            Ok(json!({ "ok": true }))
        }
        "settings.reset" => {
            conn.execute("DELETE FROM app_settings", []).map_err(|e| e.to_string())?;
            Ok(json!({ "ok": true }))
        }
        "app_flags.get" => {
            let mut out = serde_json::Map::new();
            let mut st = conn
                .prepare("SELECT key, value FROM app_flags")
                .map_err(|e| e.to_string())?;
            let rows = st
                .query_map([], |r| Ok((r.get::<_, String>(0)?, r.get::<_, String>(1)?)))
                .map_err(|e| e.to_string())?;
            for r in rows.flatten() {
                out.insert(r.0, json!(r.1));
            }
            Ok(Value::Object(out))
        }
        "app_flags.set" => {
            let key = arg["key"].as_str().ok_or("key required")?;
            let value = arg["value"].as_str().ok_or("value required")?;
            conn.execute(
                "INSERT INTO app_flags(key, value) VALUES (?1,?2) ON CONFLICT(key) DO UPDATE SET value=?2",
                params![key, value],
            )
            .map_err(|e| e.to_string())?;
            Ok(json!({ "ok": true }))
        }
        "shelf.delete" => {
            let id = arg["id"].as_i64().ok_or("id required")?;
            conn.execute("DELETE FROM shelf_items WHERE id = ?1", params![id])
                .map_err(|e| e.to_string())?;
            Ok(json!({ "ok": true }))
        }
        "shelf.clear" => {
            conn.execute("DELETE FROM shelf_items", []).map_err(|e| e.to_string())?;
            Ok(json!({ "ok": true }))
        }
        "music.fav.toggle" => {
            let path = arg["path"].as_str().ok_or("path required")?;
            let n = conn.execute("DELETE FROM music_fav WHERE path = ?1", params![path]).map_err(|e| e.to_string())?;
            if n == 0 {
                conn.execute("INSERT INTO music_fav(path, added_at) VALUES (?1,?2)", params![path, now_ms()])
                    .map_err(|e| e.to_string())?;
                Ok(json!({ "favorited": true }))
            } else {
                Ok(json!({ "favorited": false }))
            }
        }
        "music.fav.list" => {
            let mut st = conn
                .prepare("SELECT path FROM music_fav ORDER BY added_at DESC LIMIT 500")
                .map_err(|e| e.to_string())?;
            let rows = st.query_map([], |r| r.get::<_, String>(0)).map_err(|e| e.to_string())?;
            Ok(Value::Array(rows.flatten().map(|p| json!(p)).collect()))
        }
        "music.fav.is" => {
            let path = arg["path"].as_str().ok_or("path required")?;
            let n: i64 = conn
                .query_row("SELECT COUNT(*) FROM music_fav WHERE path = ?1", params![path], |r| r.get(0))
                .map_err(|e| e.to_string())?;
            Ok(json!(n > 0))
        }
        "music.history.add" => {
            let path = arg["path"].as_str().ok_or("path required")?;
            conn.execute("INSERT INTO music_history(path, played_at) VALUES (?1,?2)", params![path, now_ms()])
                .map_err(|e| e.to_string())?;
            conn.execute("DELETE FROM music_history WHERE id NOT IN (SELECT id FROM music_history ORDER BY id DESC LIMIT 50)", [])
                .map_err(|e| e.to_string())?;
            Ok(json!({ "ok": true }))
        }
        "music.history.list" => {
            let mut st = conn
                .prepare("SELECT DISTINCT path FROM music_history ORDER BY id DESC LIMIT 50")
                .map_err(|e| e.to_string())?;
            let rows = st.query_map([], |r| r.get::<_, String>(0)).map_err(|e| e.to_string())?;
            Ok(Value::Array(rows.flatten().map(|p| json!(p)).collect()))
        }
        _ => Err(format!("unknown op: {op}")),
    }
}

fn map_clip(r: &rusqlite::Row) -> rusqlite::Result<Value> {
    Ok(json!({
        "id": r.get::<_, i64>(0)?, "kind": r.get::<_, String>(1)?,
        "content": r.get::<_, String>(2)?, "pinned": r.get::<_, i64>(3)? != 0,
        "createdAt": r.get::<_, i64>(4)?,
    }))
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn db_roundtrip() {
        let path = std::env::temp_dir().join(format!("nexora_core_{}.db", std::process::id()));
        let _ = std::fs::remove_file(&path);
        init(path.to_str().unwrap()).unwrap();
        // settings
        call("settings.set", &json!({"key":"theme","value":"dark"})).unwrap();
        let s = call("settings.get", &json!({})).unwrap();
        assert_eq!(s["theme"], json!("dark"));
        // modules
        let m = call("modules.list", &json!({})).unwrap();
        assert_eq!(m.as_array().unwrap().len(), 11);
        // tasks
        let t = call("tasks.add", &json!({"title":"việc A"})).unwrap();
        assert!(t["id"].as_i64().unwrap() > 0);
        let list = call("tasks.list", &json!({})).unwrap();
        assert_eq!(list.as_array().unwrap().len(), 1);
        // notifications
        let n = call("notifications.add", &json!({"title":"hi","body":"x"})).unwrap();
        let nid = n["id"].as_i64().unwrap();
        assert_eq!(call("notifications.unread", &json!({})).unwrap(), json!(1));
        call("notifications.dismiss", &json!({"id": nid})).unwrap();
        assert_eq!(call("notifications.unread", &json!({})).unwrap(), json!(0));
        // reminders
        call("reminders.add", &json!({"body":"uống nước","remindAt": now_ms() + 60000})).unwrap();
        assert_eq!(call("reminders.list", &json!({})).unwrap().as_array().unwrap().len(), 1);
        // clipboard: add, dedupe, search, pin
        call("clipboard.add", &json!({"content":"hello"})).unwrap();
        call("clipboard.add", &json!({"content":"hello"})).unwrap();
        let cl = call("clipboard.list", &json!({})).unwrap();
        assert_eq!(cl.as_array().unwrap().len(), 1, "duplicate should dedupe");
        call("clipboard.add", &json!({"content":"world"})).unwrap();
        let found = call("clipboard.list", &json!({"query":"wor"})).unwrap();
        assert_eq!(found.as_array().unwrap().len(), 1);
        let cid = found[0]["id"].as_i64().unwrap();
        call("clipboard.pin", &json!({"id": cid})).unwrap();
        call("clipboard.clear", &json!({})).unwrap();
        let after = call("clipboard.list", &json!({})).unwrap();
        assert_eq!(after.as_array().unwrap().len(), 1, "only pinned survives clear");
        // screenshots
        call("screenshots.add", &json!({"path":"C:/shots/a.png"})).unwrap();
        call("screenshots.add", &json!({"path":"C:/shots/b.png"})).unwrap();
        assert_eq!(call("screenshots.list", &json!({})).unwrap().as_array().unwrap().len(), 2);
        let sid = call("screenshots.list", &json!({})).unwrap()[0]["id"].as_i64().unwrap();
        call("screenshots.delete", &json!({"id": sid})).unwrap();
        assert_eq!(call("screenshots.list", &json!({})).unwrap().as_array().unwrap().len(), 1);
        // file shelf: real file exists + size; missing file flagged not-exists
        let f = std::env::temp_dir().join(format!("nexora_shelf_{}.txt", std::process::id()));
        std::fs::write(&f, b"12345").unwrap();
        let fp = f.to_string_lossy().to_string();
        call("shelf.add", &json!({"path": fp})).unwrap();
        call("shelf.add", &json!({"path": "C:/no/such/file_zzz.bin"})).unwrap();
        let sh = call("shelf.list", &json!({})).unwrap();
        assert_eq!(sh.as_array().unwrap().len(), 2);
        let real = sh.as_array().unwrap().iter().find(|x| x["exists"] == json!(true)).unwrap();
        assert_eq!(real["size"].as_u64().unwrap(), 5);
        let gone = sh.as_array().unwrap().iter().find(|x| x["exists"] == json!(false)).unwrap();
        assert_eq!(gone["size"].as_u64().unwrap(), 0);
        let _ = std::fs::remove_file(&f);
        call("shelf.clear", &json!({})).unwrap();
        assert_eq!(call("shelf.list", &json!({})).unwrap().as_array().unwrap().len(), 0);
        // shelf group + settings reset + app flags
        let gid = call("shelf.add", &json!({"path":"C:/x/y.bin","grp":"work"})).unwrap()["id"].as_i64().unwrap();
        assert_eq!(call("shelf.list", &json!({})).unwrap()[0]["grp"], json!("work"));
        call("shelf.setGroup", &json!({"id": gid, "grp": "play"})).unwrap();
        assert_eq!(call("shelf.list", &json!({})).unwrap()[0]["grp"], json!("play"));
        call("app_flags.set", &json!({"key":"onboarded","value":"1"})).unwrap();
        assert_eq!(call("app_flags.get", &json!({})).unwrap()["onboarded"], json!("1"));
        call("settings.set", &json!({"key":"theme","value":"light"})).unwrap();
        call("settings.reset", &json!({})).unwrap();
        assert_eq!(call("settings.get", &json!({})).unwrap().get("theme"), None);
        call("shelf.clear", &json!({})).unwrap();
        // reminders due + markNotified
        call("reminders.add", &json!({"body":"qua han","remindAt": now_ms() - 1000})).unwrap();
        let due = call("reminders.due", &json!({})).unwrap();
        assert_eq!(due.as_array().unwrap().len(), 1, "past reminder should be due");
        let rid = due[0]["id"].as_i64().unwrap();
        call("reminders.markNotified", &json!({"id": rid})).unwrap();
        assert_eq!(call("reminders.due", &json!({})).unwrap().as_array().unwrap().len(), 0);
        // clipboard trim (the earlier pinned "world" survives clear; keep 2 newest unpinned => 3 total)
        for i in 0..5 { call("clipboard.add", &json!({"content": format!("trim-{i}")})).unwrap(); }
        call("clipboard.trim", &json!({"keep": 2})).unwrap();
        assert_eq!(call("clipboard.list", &json!({})).unwrap().as_array().unwrap().len(), 3);
        // notes pin + reminders complete + data.info/clear
        let nid2 = call("notes.add", &json!({"body":"ghi chu"})).unwrap()["id"].as_i64().unwrap();
        call("notes.pin", &json!({"id": nid2})).unwrap();
        assert_eq!(call("notes.list", &json!({})).unwrap()[0]["pinned"], json!(true));
        let rid2 = call("reminders.add", &json!({"body":"lam viec","remindAt": now_ms() + 5000})).unwrap()["id"].as_i64().unwrap();
        call("reminders.complete", &json!({"id": rid2})).unwrap();
        let di = call("data.info", &json!({})).unwrap();
        assert!(di["dbBytes"].as_i64().unwrap() > 0, "db size should be real");
        call("data.clear", &json!({})).unwrap();
        let di2 = call("data.info", &json!({})).unwrap();
        assert_eq!(di2["notes"].as_i64().unwrap(), 0);
        assert_eq!(di2["tasks"].as_i64().unwrap(), 0);
        assert_eq!(di2["clipboard"].as_i64().unwrap(), 0);
        // music favorites + history
        assert_eq!(call("music.fav.is", &json!({"path":"m/a.mp3"})).unwrap(), json!(false));
        call("music.fav.toggle", &json!({"path":"m/a.mp3"})).unwrap();
        assert_eq!(call("music.fav.is", &json!({"path":"m/a.mp3"})).unwrap(), json!(true));
        assert_eq!(call("music.fav.list", &json!({})).unwrap().as_array().unwrap().len(), 1);
        call("music.fav.toggle", &json!({"path":"m/a.mp3"})).unwrap();
        assert_eq!(call("music.fav.list", &json!({})).unwrap().as_array().unwrap().len(), 0);
        call("music.history.add", &json!({"path":"m/b.mp3"})).unwrap();
        call("music.history.add", &json!({"path":"m/b.mp3"})).unwrap();
        assert_eq!(call("music.history.list", &json!({})).unwrap().as_array().unwrap().len(), 1);
        let _ = std::fs::remove_file(&path);
    }
}

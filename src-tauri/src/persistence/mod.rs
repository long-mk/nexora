//! SQLite persistence (local-first).
//!
//! Tables are created idempotently and versioned for future migrations. Only what the
//! app owns lives here: settings + module enable/disable state. Clipboard/notification/
//! music tables are added in their own phases (plan §7), not pre-created empty.

use std::collections::HashMap;
use std::sync::Mutex;

use rusqlite::{params, Connection};
use tauri::{AppHandle, Manager};

pub struct Db {
    conn: Mutex<Connection>,
}

impl Db {
    /// Open (and if needed create) the database under the app data dir, then migrate.
    pub fn open(handle: &AppHandle) -> Result<Db, String> {
        let dir = handle
            .path()
            .app_data_dir()
            .map_err(|e| format!("app_data_dir: {e}"))?;
        std::fs::create_dir_all(&dir).map_err(|e| format!("create_dir: {e}"))?;
        let path = dir.join("nexora.db");
        let conn = Connection::open(&path).map_err(|e| format!("open db: {e}"))?;
        // WAL + busy_timeout so the clipboard monitor thread and IPC commands can share
        // the DB without SQLITE_BUSY errors.
        conn.busy_timeout(std::time::Duration::from_millis(2000)).ok();
        let db = Db {
            conn: Mutex::new(conn),
        };
        db.migrate()?;
        Ok(db)
    }

    /// Run a closure against the (locked) connection. The closure returns
    /// `Result<T, String>`; the nested Result is flattened so commands can propagate
    /// cleanly (used by core::clipboard / core::fileshelf CRUD).
    pub fn with_conn_try<T, F: FnOnce(&Connection) -> Result<T, String>>(
        &self,
        f: F,
    ) -> Result<T, String> {
        let conn = self.conn.lock().map_err(|_| "db poisoned")?;
        f(&conn)
    }

    fn migrate(&self) -> Result<(), String> {
        let conn = self.conn.lock().map_err(|_| "db poisoned")?;
        conn.execute_batch(
            "PRAGMA journal_mode=WAL;
             CREATE TABLE IF NOT EXISTS schema_version (version INTEGER NOT NULL);
             CREATE TABLE IF NOT EXISTS app_settings (
                 key   TEXT PRIMARY KEY,
                 value TEXT NOT NULL
             );
             CREATE TABLE IF NOT EXISTS module_states (
                 id      TEXT PRIMARY KEY,
                 enabled INTEGER NOT NULL DEFAULT 0
             );
             CREATE TABLE IF NOT EXISTS clipboard_items (
                 id         INTEGER PRIMARY KEY AUTOINCREMENT,
                 kind       TEXT NOT NULL,            -- 'text' | 'image'
                 text       TEXT,
                 image_path TEXT,
                 image_w    INTEGER,
                 image_h    INTEGER,
                 pinned     INTEGER NOT NULL DEFAULT 0,
                 created_at INTEGER NOT NULL
             );
             CREATE INDEX IF NOT EXISTS idx_clip_created ON clipboard_items(created_at DESC);
             CREATE TABLE IF NOT EXISTS file_shelf_items (
                 id       INTEGER PRIMARY KEY AUTOINCREMENT,
                 path     TEXT NOT NULL UNIQUE,
                 name     TEXT NOT NULL,
                 size     INTEGER NOT NULL DEFAULT 0,
                 grp      TEXT NOT NULL DEFAULT '',
                 added_at INTEGER NOT NULL
             );
             CREATE TABLE IF NOT EXISTS music_history (
                 id        INTEGER PRIMARY KEY AUTOINCREMENT,
                 path      TEXT NOT NULL,
                 title     TEXT NOT NULL,
                 artist    TEXT NOT NULL,
                 played_at INTEGER NOT NULL
             );
             CREATE TABLE IF NOT EXISTS music_favorites (
                 path     TEXT PRIMARY KEY,
                 added_at INTEGER NOT NULL
             );
             CREATE TABLE IF NOT EXISTS notifications (
                 id         INTEGER PRIMARY KEY AUTOINCREMENT,
                 source     TEXT NOT NULL,
                 title      TEXT NOT NULL,
                 body       TEXT NOT NULL,
                 priority   INTEGER NOT NULL,
                 created_at INTEGER NOT NULL,
                 read       INTEGER NOT NULL DEFAULT 0,
                 dismissed  INTEGER NOT NULL DEFAULT 0
             );
             CREATE TABLE IF NOT EXISTS notes (
                 id         INTEGER PRIMARY KEY AUTOINCREMENT,
                 body       TEXT NOT NULL,
                 pinned     INTEGER NOT NULL DEFAULT 0,
                 created_at INTEGER NOT NULL,
                 updated_at INTEGER NOT NULL
             );
             CREATE TABLE IF NOT EXISTS tasks (
                 id         INTEGER PRIMARY KEY AUTOINCREMENT,
                 title      TEXT NOT NULL,
                 done       INTEGER NOT NULL DEFAULT 0,
                 priority   INTEGER NOT NULL DEFAULT 1,
                 due_at     INTEGER,
                 created_at INTEGER NOT NULL
             );
             CREATE TABLE IF NOT EXISTS reminders (
                 id         INTEGER PRIMARY KEY AUTOINCREMENT,
                 body       TEXT NOT NULL,
                 remind_at  INTEGER NOT NULL,
                 done       INTEGER NOT NULL DEFAULT 0,
                 sent       INTEGER NOT NULL DEFAULT 0,
                 created_at INTEGER NOT NULL
             );
             CREATE TABLE IF NOT EXISTS pomodoro_sessions (
                 id         INTEGER PRIMARY KEY AUTOINCREMENT,
                 started_at INTEGER NOT NULL,
                 ended_at   INTEGER NOT NULL,
                 work_secs  INTEGER NOT NULL,
                 completed  INTEGER NOT NULL
             );
               CREATE TABLE IF NOT EXISTS screenshot_items (
                   id         INTEGER PRIMARY KEY AUTOINCREMENT,
                   path       TEXT NOT NULL,
                   width      INTEGER NOT NULL DEFAULT 0,
                   height     INTEGER NOT NULL DEFAULT 0,
                   created_at INTEGER NOT NULL,
                   ocr_text   TEXT,
                   ocr_lang   TEXT,
                   permanent  INTEGER NOT NULL DEFAULT 0,
                   trashed    INTEGER NOT NULL DEFAULT 0
               );
               INSERT INTO schema_version (version)
                   SELECT 7 WHERE NOT EXISTS (SELECT 1 FROM schema_version);",
         )
         .map_err(|e| format!("migrate: {e}"))?;
        // Idempotent column add for DBs created before the permanent/temp screenshot split.
        let has_permanent: bool = conn
            .prepare("SELECT 1 FROM pragma_table_info('screenshot_items') WHERE name = 'permanent'")
            .and_then(|mut s| Ok(s.exists([]).unwrap_or(false)))
            .unwrap_or(false);
        if !has_permanent {
            conn.execute(
                "ALTER TABLE screenshot_items ADD COLUMN permanent INTEGER NOT NULL DEFAULT 0",
                [],
            )
            .map_err(|e| format!("migrate permanent: {e}"))?;
        }
        // Idempotent column add for DBs created before the NEXORA trash feature.
        let has_trashed: bool = conn
            .prepare("SELECT 1 FROM pragma_table_info('screenshot_items') WHERE name = 'trashed'")
            .and_then(|mut s| Ok(s.exists([]).unwrap_or(false)))
            .unwrap_or(false);
        if !has_trashed {
            conn.execute(
                "ALTER TABLE screenshot_items ADD COLUMN trashed INTEGER NOT NULL DEFAULT 0",
                [],
            )
            .map_err(|e| format!("migrate trashed: {e}"))?;
        }
        Ok(())
    }

    // ---- Settings ---------------------------------------------------------

    pub fn get_setting(&self, key: &str) -> Result<Option<String>, String> {
        let conn = self.conn.lock().map_err(|_| "db poisoned")?;
        let mut stmt = conn
            .prepare("SELECT value FROM app_settings WHERE key = ?1")
            .map_err(|e| e.to_string())?;
        let mut rows = stmt
            .query_map(params![key], |r| r.get::<_, String>(0))
            .map_err(|e| e.to_string())?;
        match rows.next() {
            Some(r) => r.map(Some).map_err(|e| e.to_string()),
            None => Ok(None),
        }
    }

    pub fn set_setting(&self, key: &str, value: &str) -> Result<(), String> {
        let conn = self.conn.lock().map_err(|_| "db poisoned")?;
        conn.execute(
            "INSERT INTO app_settings (key, value) VALUES (?1, ?2)
             ON CONFLICT(key) DO UPDATE SET value = excluded.value",
            params![key, value],
        )
        .map_err(|e| e.to_string())?;
        Ok(())
    }

    #[allow(dead_code)]
    pub fn all_settings(&self) -> HashMap<String, String> {
        let mut map = HashMap::new();
        if let Ok(conn) = self.conn.lock() {
            if let Ok(mut stmt) = conn.prepare("SELECT key, value FROM app_settings") {
                if let Ok(rows) = stmt.query_map([], |r| {
                    Ok((r.get::<_, String>(0)?, r.get::<_, String>(1)?))
                }) {
                    for row in rows.flatten() {
                        map.insert(row.0, row.1);
                    }
                }
            }
        }
        map
    }

    // ---- Module states ----------------------------------------------------

    pub fn module_states(&self) -> HashMap<String, bool> {
        let mut map = HashMap::new();
        if let Ok(conn) = self.conn.lock() {
            if let Ok(mut stmt) = conn.prepare("SELECT id, enabled FROM module_states") {
                if let Ok(rows) = stmt.query_map([], |r| {
                    Ok((
                        r.get::<_, String>(0)?,
                        r.get::<_, i64>(1)? != 0,
                    ))
                }) {
                    for row in rows.flatten() {
                        map.insert(row.0, row.1);
                    }
                }
            }
        }
        map
    }

    /// Insert a module's default only if it has no stored choice yet.
    pub fn set_module_if_absent(&self, id: &str, default_enabled: bool) -> Result<(), String> {
        let conn = self.conn.lock().map_err(|_| "db poisoned")?;
        conn.execute(
            "INSERT INTO module_states (id, enabled) VALUES (?1, ?2)
             ON CONFLICT(id) DO NOTHING",
            params![id, default_enabled as i64],
        )
        .map_err(|e| e.to_string())?;
        Ok(())
    }

    pub fn set_module_enabled(&self, id: &str, enabled: bool) -> Result<(), String> {
        let conn = self.conn.lock().map_err(|_| "db poisoned")?;
        conn.execute(
            "INSERT INTO module_states (id, enabled) VALUES (?1, ?2)
             ON CONFLICT(id) DO UPDATE SET enabled = excluded.enabled",
            params![id, enabled as i64],
        )
        .map_err(|e| e.to_string())?;
        Ok(())
    }

    // ---- Maintenance ------------------------------------------------------

    /// Remove every persisted setting (theme, accent, island_size, hotkeys, flags).
    pub fn clear_settings(&self) -> Result<(), String> {
        let conn = self.conn.lock().map_err(|_| "db poisoned")?;
        conn.execute("DELETE FROM app_settings", []).map_err(|e| e.to_string())?;
        Ok(())
    }

    /// Remove every module enable/disable choice so defaults are re-seeded.
    pub fn clear_module_states(&self) -> Result<(), String> {
        let conn = self.conn.lock().map_err(|_| "db poisoned")?;
        conn.execute("DELETE FROM module_states", []).map_err(|e| e.to_string())?;
        Ok(())
    }
}

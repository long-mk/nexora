//! Notification center (Phase 4).
//!
//! Scope is deliberately honest (plan §4.4): reading *other apps'* Windows toast
//! notifications is not reliably available to an unpackaged desktop app, so NEXORA does
//! not fake it. Instead this is NEXORA's own notification center — real events the app
//! raises (module changes, capture issues, now-playing, …) with priority, read/dismiss,
//! do-not-disturb and retention. The UI states the OS-access limitation plainly.
//!
//! CRUD is pure over `&Connection` for unit tests.

use rusqlite::{params, Connection};
use serde::Serialize;
use std::sync::atomic::AtomicBool;

#[allow(dead_code)]
pub const P_LOW: u8 = 0;
pub const P_NORMAL: u8 = 1;
#[allow(dead_code)]
pub const P_HIGH: u8 = 2;

pub const MAX_KEEP: i64 = 200;

#[derive(Serialize, Clone, Debug)]
pub struct Notification {
    pub id: i64,
    pub source: String,
    pub title: String,
    pub body: String,
    pub priority: u8,
    pub created_at: i64,
    pub read: bool,
    pub dismissed: bool,
}

/// Runtime do-not-disturb switch (persisted separately in settings).
pub struct NotifyCtl {
    pub dnd: AtomicBool,
}

pub fn notify(
    conn: &Connection,
    source: &str,
    title: &str,
    body: &str,
    priority: u8,
    now: i64,
) -> Result<i64, String> {
    conn.execute(
        "INSERT INTO notifications (source, title, body, priority, created_at, read, dismissed)
         VALUES (?1, ?2, ?3, ?4, ?5, 0, 0)",
        params![source, title, body, priority as i64, now],
    )
    .map_err(|e| e.to_string())?;
    let id = conn.last_insert_rowid();
    let _ = prune(conn, MAX_KEEP);
    Ok(id)
}

pub fn list(conn: &Connection, include_dismissed: bool, limit: i64) -> Result<Vec<Notification>, String> {
    let sql = if include_dismissed {
        "SELECT id, source, title, body, priority, created_at, read, dismissed
         FROM notifications ORDER BY dismissed ASC, priority DESC, id DESC LIMIT ?1"
    } else {
        "SELECT id, source, title, body, priority, created_at, read, dismissed
         FROM notifications WHERE dismissed = 0 ORDER BY priority DESC, id DESC LIMIT ?1"
    };
    let mut stmt = conn.prepare(sql).map_err(|e| e.to_string())?;
    let rows = stmt
        .query_map(params![limit], map_row)
        .map_err(|e| e.to_string())?;
    Ok(rows.flatten().collect())
}

fn map_row(r: &rusqlite::Row) -> rusqlite::Result<Notification> {
    Ok(Notification {
        id: r.get(0)?,
        source: r.get(1)?,
        title: r.get(2)?,
        body: r.get(3)?,
        priority: r.get::<_, i64>(4)? as u8,
        created_at: r.get(5)?,
        read: r.get::<_, i64>(6)? != 0,
        dismissed: r.get::<_, i64>(7)? != 0,
    })
}

pub fn mark_read(conn: &Connection, id: i64) -> Result<(), String> {
    conn.execute("UPDATE notifications SET read = 1 WHERE id = ?1", params![id])
        .map_err(|e| e.to_string())?;
    Ok(())
}

pub fn mark_all_read(conn: &Connection) -> Result<(), String> {
    conn.execute("UPDATE notifications SET read = 1 WHERE dismissed = 0", [])
        .map_err(|e| e.to_string())?;
    Ok(())
}

pub fn dismiss(conn: &Connection, id: i64) -> Result<(), String> {
    conn.execute("UPDATE notifications SET dismissed = 1 WHERE id = ?1", params![id])
        .map_err(|e| e.to_string())?;
    Ok(())
}

pub fn clear(conn: &Connection) -> Result<(), String> {
    conn.execute("DELETE FROM notifications", []).map_err(|e| e.to_string())?;
    Ok(())
}

pub fn unread_count(conn: &Connection) -> Result<i64, String> {
    let n: i64 = conn
        .query_row(
            "SELECT COUNT(*) FROM notifications WHERE read = 0 AND dismissed = 0",
            [],
            |r| r.get(0),
        )
        .unwrap_or(0);
    Ok(n)
}

/// The most recent non-dismissed, unread notification (for Island surfacing).
pub fn latest_active(conn: &Connection) -> Result<Option<Notification>, String> {
    let mut stmt = conn
        .prepare(
            "SELECT id, source, title, body, priority, created_at, read, dismissed
             FROM notifications WHERE dismissed = 0 AND read = 0
             ORDER BY priority DESC, id DESC LIMIT 1",
        )
        .map_err(|e| e.to_string())?;
    let mut rows = stmt.query_map([], map_row).map_err(|e| e.to_string())?;
    match rows.next() {
        Some(r) => Ok(Some(r.map_err(|e| e.to_string())?)),
        None => Ok(None),
    }
}

pub fn prune(conn: &Connection, max: i64) -> Result<(), String> {
    conn.execute(
        "DELETE FROM notifications WHERE id NOT IN
         (SELECT id FROM notifications ORDER BY id DESC LIMIT ?1)",
        params![max],
    )
    .map_err(|e| e.to_string())?;
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;

    fn conn() -> Connection {
        let c = Connection::open_in_memory().unwrap();
        c.execute_batch(
            "CREATE TABLE notifications (
                id INTEGER PRIMARY KEY AUTOINCREMENT, source TEXT NOT NULL,
                title TEXT NOT NULL, body TEXT NOT NULL, priority INTEGER NOT NULL,
                created_at INTEGER NOT NULL, read INTEGER NOT NULL DEFAULT 0,
                dismissed INTEGER NOT NULL DEFAULT 0);",
        )
        .unwrap();
        c
    }

    #[test]
    fn notify_list_unread_read() {
        let c = conn();
        let id = notify(&c, "system", "Hello", "body", P_NORMAL, 1).unwrap();
        assert!(id > 0);
        assert_eq!(unread_count(&c).unwrap(), 1);
        mark_read(&c, id).unwrap();
        assert_eq!(unread_count(&c).unwrap(), 0);
    }

    #[test]
    fn priority_ordering_and_dismiss() {
        let c = conn();
        notify(&c, "a", "low", "", P_LOW, 1).unwrap();
        notify(&c, "b", "high", "", P_HIGH, 2).unwrap();
        let items = list(&c, false, 10).unwrap();
        assert_eq!(items[0].title, "high", "higher priority first");
        dismiss(&c, items[0].id).unwrap();
        let after = list(&c, false, 10).unwrap();
        assert_eq!(after.len(), 1, "dismissed hidden by default");
        assert_eq!(list(&c, true, 10).unwrap().len(), 2, "included when asked");
    }

    #[test]
    fn latest_active_and_prune() {
        let c = conn();
        for i in 0..250 {
            notify(&c, "s", &format!("n{i}"), "", P_NORMAL, i).unwrap();
        }
        assert_eq!(list(&c, false, 500).unwrap().len(), MAX_KEEP as usize, "pruned to cap");
        let la = latest_active(&c).unwrap();
        assert!(la.is_some());
        mark_all_read(&c).unwrap();
        assert!(latest_active(&c).unwrap().is_none(), "no unread after mark_all_read");
    }
}

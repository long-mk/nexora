//! Clipboard history (Phase 5).
//!
//! Local-only capture of text + images with dedupe, pin, search, delete and a size cap.
//! Privacy (plan §4.6, §8): clipboard contents are stored ONLY in the local SQLite DB —
//! never written to logs. Images are kept as raw RGBA files under the app cache dir and
//! served to the UI as base64 on demand (no `image` crate dependency).
//!
//! The CRUD functions take a `&Connection` so they are unit-testable against an
//! in-memory DB; the background monitor opens its own connection to the same file.

use std::path::{Path, PathBuf};
use std::sync::atomic::{AtomicBool, AtomicU64, Ordering};
use std::sync::Arc;
use std::time::Duration;

use rusqlite::{params, Connection};
use serde::Serialize;
use tauri::{AppHandle, Emitter};

use crate::core::event_bus as bus;

pub const MAX_ITEMS: i64 = 200;

#[derive(Serialize, Clone, Debug)]
pub struct ClipboardItem {
    pub id: i64,
    pub kind: String,
    pub text: Option<String>,
    pub image_w: Option<i64>,
    pub image_h: Option<i64>,
    pub pinned: bool,
    pub created_at: i64,
}

#[derive(Serialize)]
pub struct ImageData {
    pub base64: String,
    pub width: i64,
    pub height: i64,
}

// ---- Pure CRUD (testable) -------------------------------------------------

/// Insert a text item. Returns None when it duplicates the most recent text item.
pub fn insert_text(conn: &Connection, text: &str, now: i64) -> Result<Option<i64>, String> {
    let trimmed = text.trim_end_matches(['\r', '\n']);
    if trimmed.trim().is_empty() {
        return Ok(None);
    }
    let last: Option<String> = conn
        .query_row(
            "SELECT text FROM clipboard_items WHERE kind='text' ORDER BY id DESC LIMIT 1",
            [],
            |r| r.get(0),
        )
        .ok()
        .flatten();
    if last.as_deref() == Some(trimmed) {
        return Ok(None);
    }
    conn.execute(
        "INSERT INTO clipboard_items (kind, text, pinned, created_at) VALUES ('text', ?1, 0, ?2)",
        params![trimmed, now],
    )
    .map_err(|e| e.to_string())?;
    Ok(Some(conn.last_insert_rowid()))
}

/// Insert an already-written image item (path + dims).
pub fn insert_image(
    conn: &Connection,
    path: &str,
    w: i64,
    h: i64,
    now: i64,
) -> Result<i64, String> {
    conn.execute(
        "INSERT INTO clipboard_items (kind, image_path, image_w, image_h, pinned, created_at)
         VALUES ('image', ?1, ?2, ?3, 0, ?4)",
        params![path, w, h, now],
    )
    .map_err(|e| e.to_string())?;
    Ok(conn.last_insert_rowid())
}

/// List items, newest first (pinned surfaced first). Optional text search.
pub fn list(conn: &Connection, query: Option<&str>, limit: i64) -> Result<Vec<ClipboardItem>, String> {
    let mut out = Vec::new();
    if let Some(q) = query.filter(|s| !s.trim().is_empty()) {
        let like = format!("%{}%", q.replace('%', "").replace('_', ""));
        let mut stmt = conn
            .prepare(
                "SELECT id, kind, text, image_w, image_h, pinned, created_at
                 FROM clipboard_items WHERE kind='text' AND text LIKE ?1
                 ORDER BY pinned DESC, id DESC LIMIT ?2",
            )
            .map_err(|e| e.to_string())?;
        let rows = stmt
            .query_map(params![like, limit], map_item)
            .map_err(|e| e.to_string())?;
        for r in rows.flatten() {
            out.push(r);
        }
    } else {
        let mut stmt = conn
            .prepare(
                "SELECT id, kind, text, image_w, image_h, pinned, created_at
                 FROM clipboard_items ORDER BY pinned DESC, id DESC LIMIT ?1",
            )
            .map_err(|e| e.to_string())?;
        let rows = stmt.query_map(params![limit], map_item).map_err(|e| e.to_string())?;
        for r in rows.flatten() {
            out.push(r);
        }
    }
    Ok(out)
}

fn map_item(r: &rusqlite::Row) -> rusqlite::Result<ClipboardItem> {
    Ok(ClipboardItem {
        id: r.get(0)?,
        kind: r.get(1)?,
        text: r.get(2)?,
        image_w: r.get(3)?,
        image_h: r.get(4)?,
        pinned: r.get::<_, i64>(5)? != 0,
        created_at: r.get(6)?,
    })
}

pub fn set_pinned(conn: &Connection, id: i64, pinned: bool) -> Result<(), String> {
    conn.execute(
        "UPDATE clipboard_items SET pinned = ?1 WHERE id = ?2",
        params![pinned as i64, id],
    )
    .map_err(|e| e.to_string())?;
    Ok(())
}

/// Delete one item; returns its image path (if any) so the caller can remove the file.
pub fn delete(conn: &Connection, id: i64) -> Result<Option<String>, String> {
    let path: Option<String> = conn
        .query_row(
            "SELECT image_path FROM clipboard_items WHERE id = ?1",
            params![id],
            |r| r.get(0),
        )
        .ok()
        .flatten();
    conn.execute("DELETE FROM clipboard_items WHERE id = ?1", params![id])
        .map_err(|e| e.to_string())?;
    Ok(path)
}

/// Clear history; if keep_pinned, only non-pinned rows are removed. Returns removed image paths.
pub fn clear(conn: &Connection, keep_pinned: bool) -> Result<Vec<String>, String> {
    let clause = if keep_pinned { "WHERE pinned = 0" } else { "" };
    let mut paths = Vec::new();
    {
        let mut stmt = conn
            .prepare(&format!("SELECT image_path FROM clipboard_items {clause}"))
            .map_err(|e| e.to_string())?;
        let rows = stmt
            .query_map([], |r| r.get::<_, Option<String>>(0))
            .map_err(|e| e.to_string())?;
        for r in rows.flatten() {
            if let Some(p) = r {
                paths.push(p);
            }
        }
    }
    conn.execute(&format!("DELETE FROM clipboard_items {clause}"), [])
        .map_err(|e| e.to_string())?;
    Ok(paths)
}

/// Keep at most `max` non-pinned items; returns removed image paths.
pub fn trim(conn: &Connection, max: i64) -> Result<Vec<String>, String> {
    let mut to_delete = Vec::new();
    {
        let mut stmt = conn
            .prepare(
                "SELECT id, image_path FROM clipboard_items WHERE pinned = 0
                 ORDER BY id DESC LIMIT -1 OFFSET ?1",
            )
            .map_err(|e| e.to_string())?;
        let rows = stmt
            .query_map(params![max], |r| {
                Ok((r.get::<_, i64>(0)?, r.get::<_, Option<String>>(1)?))
            })
            .map_err(|e| e.to_string())?;
        for r in rows.flatten() {
            to_delete.push(r);
        }
    }
    let mut paths = Vec::new();
    for (id, p) in &to_delete {
        conn.execute("DELETE FROM clipboard_items WHERE id = ?1", params![id])
            .map_err(|e| e.to_string())?;
        if let Some(pp) = p {
            paths.push(pp.clone());
        }
    }
    Ok(paths)
}

/// Newest clipboard row: (kind, text, created_at) — used by Island arbitration.
pub fn latest(conn: &Connection) -> Result<Option<(String, Option<String>, i64)>, String> {
    let row = conn
        .query_row(
            "SELECT kind, text, created_at FROM clipboard_items ORDER BY id DESC LIMIT 1",
            [],
            |r| Ok((r.get::<_, String>(0)?, r.get::<_, Option<String>>(1)?, r.get::<_, i64>(2)?)),
        )
        .ok();
    Ok(row)
}

pub fn image_meta(conn: &Connection, id: i64) -> Result<Option<(String, i64, i64)>, String> {
    let row = conn
        .query_row(
            "SELECT image_path, image_w, image_h FROM clipboard_items WHERE id = ?1 AND kind='image'",
            params![id],
            |r| Ok((r.get::<_, Option<String>>(0)?, r.get::<_, Option<i64>>(1)?, r.get::<_, Option<i64>>(2)?)),
        )
        .ok();
    Ok(row.and_then(|(p, w, h)| Some((p?, w?, h?))))
}

// ---- Background monitor ---------------------------------------------------

#[cfg(windows)]
#[link(name = "user32")]
extern "system" {
    fn GetClipboardSequenceNumber() -> u32;
}

/// Shared runtime switches for the clipboard monitor, managed once by Tauri.
/// `enabled` mirrors the Clipboard module state (privacy-first: off by default).
pub struct ClipboardCtl {
    pub enabled: AtomicBool,
    pub paused: AtomicBool,
}

pub fn spawn(
    app: AppHandle,
    db_path: PathBuf,
    img_dir: PathBuf,
    ctl: Arc<ClipboardCtl>,
) {
    std::thread::spawn(move || {
        let conn = match Connection::open(&db_path) {
            Ok(c) => {
                let _ = c.busy_timeout(Duration::from_millis(2000));
                c
            }
            Err(e) => {
                eprintln!("[NEXORA] clipboard monitor: cannot open db: {e}");
                return;
            }
        };
        let _ = std::fs::create_dir_all(&img_dir);
        let counter = AtomicU64::new(0);
        let mut clipboard = arboard::Clipboard::new();
        let mut last_seq: u32 = 0;

        loop {
            std::thread::sleep(Duration::from_millis(700));
            let clip_on = ctl.enabled.load(Ordering::Relaxed) && !ctl.paused.load(Ordering::Relaxed);
            if !clip_on {
                continue;
            }
            if clipboard.is_err() {
                clipboard = arboard::Clipboard::new();
                if clipboard.is_err() {
                    continue;
                }
            }
            let cb = match clipboard.as_mut() {
                Ok(c) => c,
                Err(_) => continue,
            };

            #[cfg(windows)]
            {
                let seq = unsafe { GetClipboardSequenceNumber() };
                if seq == last_seq {
                    continue; // nothing changed since last poll
                }
                last_seq = seq;
            }

            // arboard 3.7 has no contains_* probes: try text, else image. Gated by the
            // clipboard sequence number above, so this only runs on real changes.
            if let Ok(text) = cb.get_text() {
                if clip_on {
                    if let Ok(Some(id)) = insert_text(&conn, &text, crate::now_unix_ms() as i64) {
                        let _ = app.emit(
                            bus::CLIPBOARD_ITEM_ADDED,
                            serde_json::json!({ "id": id, "kind": "text" }),
                        );
                    }
                }
            } else if let Ok(img) = cb.get_image() {
                let w = img.width as i64;
                let h = img.height as i64;
                if w > 0 && h > 0 && w * h <= 8000 * 8000 {
                    // Clipboard history image (only when the module is on).
                    if clip_on {
                        let name = format!(
                            "img_{}_{}.rgba",
                            crate::now_unix_ms(),
                            counter.fetch_add(1, Ordering::Relaxed)
                        );
                        let file = img_dir.join(&name);
                        if write_rgba(&file, &img.bytes) {
                            if let Ok(id) = insert_image(
                                &conn,
                                &file.to_string_lossy(),
                                w,
                                h,
                                crate::now_unix_ms() as i64,
                            ) {
                                let _ = app.emit(
                                    bus::CLIPBOARD_ITEM_ADDED,
                                    serde_json::json!({ "id": id, "kind": "image" }),
                                );
                            }
                        }
                    }
                    // (Screenshot auto-capture removed: Screen Tools now mirrors the OS folder
                    // directly, so there is a single copy and no clipboard capture here.)
                }
            }

            if clip_on {
                if let Ok(paths) = trim(&conn, MAX_ITEMS) {
                    for p in paths {
                        let _ = std::fs::remove_file(p);
                    }
                }
            }
        }
    });
}

fn write_rgba(path: &Path, data: &[u8]) -> bool {
    std::fs::write(path, data).is_ok()
}

/// Decode a stored image to base64 for the UI.
pub fn image_data(conn: &Connection, id: i64) -> Result<Option<ImageData>, String> {
    if let Some((path, w, h)) = image_meta(conn, id)? {
        let bytes = std::fs::read(&path).map_err(|e| e.to_string())?;
        use base64::{engine::general_purpose::STANDARD as B64, Engine};
        Ok(Some(ImageData {
            base64: B64.encode(&bytes),
            width: w,
            height: h,
        }))
    } else {
        Ok(None)
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    fn conn() -> Connection {
        let c = Connection::open_in_memory().unwrap();
        c.execute_batch(
            "CREATE TABLE clipboard_items (
                id INTEGER PRIMARY KEY AUTOINCREMENT, kind TEXT NOT NULL, text TEXT,
                image_path TEXT, image_w INTEGER, image_h INTEGER,
                pinned INTEGER NOT NULL DEFAULT 0, created_at INTEGER NOT NULL);",
        )
        .unwrap();
        c
    }

    #[test]
    fn dedupe_and_order() {
        let c = conn();
        assert!(insert_text(&c, "hello", 1).unwrap().is_some());
        assert!(insert_text(&c, "hello", 2).unwrap().is_none(), "consecutive dup skipped");
        assert!(insert_text(&c, "world", 3).unwrap().is_some());
        let items = list(&c, None, 50).unwrap();
        assert_eq!(items.len(), 2);
        assert_eq!(items[0].text.as_deref(), Some("world"), "newest first");
    }

    #[test]
    fn search_and_delete() {
        let c = conn();
        let id1 = insert_text(&c, "apple pie", 10).unwrap().unwrap();
        insert_text(&c, "banana", 20).unwrap().unwrap();
        let found = list(&c, Some("apple"), 50).unwrap();
        assert_eq!(found.len(), 1);
        set_pinned(&c, id1, true).unwrap();
        let removed_img = delete(&c, id1).unwrap();
        assert!(removed_img.is_none(), "text item has no image file");
        assert_eq!(list(&c, None, 50).unwrap().len(), 1);
    }

    #[test]
    fn trim_keeps_pinned() {
        let c = conn();
        for i in 0..10 {
            insert_text(&c, &format!("item {i}"), 100 + i).unwrap();
        }
        let oldest = list(&c, None, 100).unwrap().last().unwrap().id;
        set_pinned(&c, oldest, true).unwrap();
        let _removed = trim(&c, 5).unwrap();
        let all = list(&c, None, 100).unwrap();
        let nonpinned = all.iter().filter(|x| !x.pinned).count();
        assert!(nonpinned <= 5, "non-pinned capped at max");
        assert!(all.iter().any(|x| x.pinned), "pinned survives trim");
    }
}

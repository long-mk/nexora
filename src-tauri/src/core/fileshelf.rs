//! File Shelf (Phase 5).
//!
//! A temporary staging area for files the user drags in. It stores **references**
//! (path + metadata) only. Crucially, "remove from shelf" NEVER deletes the original
//! file (plan §4.7, §8) — that distinction is enforced here and in the UI copy.
//!
//! CRUD functions take `&Connection` so they are unit-tested against an in-memory DB.

use std::path::PathBuf;

use rusqlite::{params, Connection};
use serde::Serialize;

#[derive(Serialize, Clone, Debug)]
pub struct ShelfItem {
    pub id: i64,
    pub path: String,
    pub name: String,
    pub size: i64,
    pub group: String,
    pub added_at: i64,
}

/// Add file paths to the shelf. Returns the items actually added (existing files only).
/// Re-adding the same path refreshes its order (added_at) rather than duplicating.
pub fn add_paths(conn: &Connection, paths: &[PathBuf], now: i64) -> Result<Vec<ShelfItem>, String> {
    let mut added = Vec::new();
    for p in paths {
        let canonical = match std::fs::canonicalize(p) {
            Ok(c) => c,
            Err(_) => continue, // skip paths that don't exist / aren't accessible
        };
        let meta = match std::fs::metadata(&canonical) {
            Ok(m) => m,
            Err(_) => continue,
        };
        if !meta.is_file() {
            continue; // shelf stages files, not directories
        }
        let path_str = canonical.to_string_lossy().to_string();
        let name = canonical
            .file_name()
            .map(|n| n.to_string_lossy().to_string())
            .unwrap_or_else(|| path_str.clone());
        let size = meta.len() as i64;

        conn.execute(
            "INSERT INTO file_shelf_items (path, name, size, grp, added_at)
             VALUES (?1, ?2, ?3, '', ?4)
             ON CONFLICT(path) DO UPDATE SET added_at = excluded.added_at, name = excluded.name, size = excluded.size",
            params![path_str, name, size, now],
        )
        .map_err(|e| e.to_string())?;

        let id = conn
            .query_row(
                "SELECT id FROM file_shelf_items WHERE path = ?1",
                params![path_str],
                |r| r.get::<_, i64>(0),
            )
            .map_err(|e| e.to_string())?;
        added.push(ShelfItem {
            id,
            path: path_str,
            name,
            size,
            group: String::new(),
            added_at: now,
        });
    }
    Ok(added)
}

pub fn list(conn: &Connection) -> Result<Vec<ShelfItem>, String> {
    let mut stmt = conn
        .prepare("SELECT id, path, name, size, grp, added_at FROM file_shelf_items ORDER BY added_at DESC, id DESC")
        .map_err(|e| e.to_string())?;
    let rows = stmt
        .query_map([], |r| {
            Ok(ShelfItem {
                id: r.get(0)?,
                path: r.get(1)?,
                name: r.get(2)?,
                size: r.get(3)?,
                group: r.get(4)?,
                added_at: r.get(5)?,
            })
        })
        .map_err(|e| e.to_string())?;
    Ok(rows.flatten().collect())
}

pub fn get_path(conn: &Connection, id: i64) -> Result<Option<(String, String)>, String> {
    Ok(conn
        .query_row(
            "SELECT path, name FROM file_shelf_items WHERE id = ?1",
            params![id],
            |r| Ok((r.get(0)?, r.get(1)?)),
        )
        .ok())
}

/// Most recent added_at timestamp (for Island behavior: "did the user just drop files?").
pub fn latest_added(conn: &Connection) -> Result<Option<i64>, String> {
    Ok(conn
        .query_row("SELECT MAX(added_at) FROM file_shelf_items", [], |r| r.get::<_, Option<i64>>(0))
        .map_err(|e| e.to_string())?)
}

pub fn set_group(conn: &Connection, id: i64, group: &str) -> Result<(), String> {
    let g: String = group.chars().take(40).collect();
    conn.execute(
        "UPDATE file_shelf_items SET grp = ?1 WHERE id = ?2",
        params![g, id],
    )
    .map_err(|e| e.to_string())?;
    Ok(())
}

/// Remove an entry from the SHELF ONLY. Does not touch the original file.
pub fn remove(conn: &Connection, id: i64) -> Result<(), String> {
    conn.execute("DELETE FROM file_shelf_items WHERE id = ?1", params![id])
        .map_err(|e| e.to_string())?;
    Ok(())
}

/// Clear the whole shelf. Never deletes any original file.
pub fn clear(conn: &Connection) -> Result<(), String> {
    conn.execute("DELETE FROM file_shelf_items", [])
        .map_err(|e| e.to_string())?;
    Ok(())
}

#[cfg(test)]
mod tests {
    use super::*;
    use std::io::Write;

    fn conn() -> Connection {
        let c = Connection::open_in_memory().unwrap();
        c.execute_batch(
            "CREATE TABLE file_shelf_items (
                id INTEGER PRIMARY KEY AUTOINCREMENT, path TEXT NOT NULL UNIQUE,
                name TEXT NOT NULL, size INTEGER NOT NULL DEFAULT 0,
                grp TEXT NOT NULL DEFAULT '', added_at INTEGER NOT NULL);",
        )
        .unwrap();
        c
    }

    fn temp_file(name: &str, content: &[u8]) -> PathBuf {
        let mut dir = std::env::temp_dir();
        dir.push(format!("nexora_shelf_test_{}", std::process::id()));
        std::fs::create_dir_all(&dir).unwrap();
        let mut f = dir.clone();
        f.push(name);
        let mut file = std::fs::File::create(&f).unwrap();
        file.write_all(content).unwrap();
        f
    }

    #[test]
    fn add_list_group_remove_never_deletes_original() {
        let c = conn();
        let file = temp_file("a.txt", b"hello world");
        let added = add_paths(&c, &[file.clone()], 1).unwrap();
        assert_eq!(added.len(), 1);
        assert!(added[0].size == 11);

        let items = list(&c).unwrap();
        assert_eq!(items.len(), 1);

        set_group(&c, items[0].id, "work").unwrap();
        assert_eq!(list(&c).unwrap()[0].group, "work");

        // Re-adding same path must not duplicate.
        add_paths(&c, &[file.clone()], 2).unwrap();
        assert_eq!(list(&c).unwrap().len(), 1);

        // Remove from shelf — the ORIGINAL FILE MUST STILL EXIST.
        remove(&c, items[0].id).unwrap();
        assert!(list(&c).unwrap().is_empty());
        assert!(file.exists(), "remove from shelf must NOT delete the original file");

        // Cleanup test artifact.
        let _ = std::fs::remove_file(&file);
    }

    #[test]
    fn add_skips_missing_paths() {
        let c = conn();
        let bogus = PathBuf::from("Z:\\definitely\\not\\here\\xyz.bin");
        let added = add_paths(&c, &[bogus], 1).unwrap();
        assert!(added.is_empty(), "non-existent path is not added");
    }
}

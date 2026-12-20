//! Screen Tools (Phase 6): receive screenshots from the clipboard, import image files,
//! keep a recent shelf, preview, and run real Windows OCR (Vietnamese/English).
//!
//! Per the plan, NEXORA does NOT rebuild OS screenshot capture (Win+Shift+S exists) — it
//! receives images already on the clipboard or imported by the user. OCR results are stored
//! per item; failures surface honestly. CRUD is pure over `&Connection` for unit tests.

use std::path::Path;

use base64::{engine::general_purpose::STANDARD as B64, Engine};
use rusqlite::{params, Connection};
use serde::Serialize;

use crate::platform::windows::ocr;

#[derive(Serialize, Clone, Debug)]
pub struct ScreenshotItem {
    pub id: i64,
    pub path: String,
    pub width: i64,
    pub height: i64,
    pub created_at: i64,
    pub ocr_text: Option<String>,
    pub ocr_lang: Option<String>,
}

pub fn add(conn: &Connection, path: &str, w: i64, h: i64, now: i64) -> Result<i64, String> {
    conn.execute(
        "INSERT INTO screenshot_items (path, width, height, created_at, ocr_text, ocr_lang)
         VALUES (?1, ?2, ?3, ?4, NULL, NULL)",
        params![path, w, h, now],
    )
    .map_err(|e| e.to_string())?;
    Ok(conn.last_insert_rowid())
}

pub fn list(conn: &Connection, limit: i64) -> Result<Vec<ScreenshotItem>, String> {
    let mut stmt = conn
        .prepare("SELECT id, path, width, height, created_at, ocr_text, ocr_lang FROM screenshot_items ORDER BY id DESC LIMIT ?1")
        .map_err(|e| e.to_string())?;
    let rows = stmt
        .query_map(params![limit], |r| {
            Ok(ScreenshotItem {
                id: r.get(0)?,
                path: r.get(1)?,
                width: r.get(2)?,
                height: r.get(3)?,
                created_at: r.get(4)?,
                ocr_text: r.get(5)?,
                ocr_lang: r.get(6)?,
            })
        })
        .map_err(|e| e.to_string())?;
    Ok(rows.flatten().collect())
}

pub fn get_path(conn: &Connection, id: i64) -> Result<Option<String>, String> {
    Ok(conn
        .query_row("SELECT path FROM screenshot_items WHERE id = ?1", params![id], |r| r.get(0))
        .ok())
}

pub fn set_ocr(conn: &Connection, id: i64, text: &str, lang: &str) -> Result<(), String> {
    conn.execute(
        "UPDATE screenshot_items SET ocr_text = ?1, ocr_lang = ?2 WHERE id = ?3",
        params![text, lang, id],
    )
    .map_err(|e| e.to_string())?;
    Ok(())
}

pub fn delete(conn: &Connection, id: i64) -> Result<Option<String>, String> {
    let path = get_path(conn, id)?;
    conn.execute("DELETE FROM screenshot_items WHERE id = ?1", params![id])
        .map_err(|e| e.to_string())?;
    Ok(path)
}

pub fn clear(conn: &Connection) -> Result<Vec<String>, String> {
    let mut paths = Vec::new();
    {
        let mut stmt = conn
            .prepare("SELECT path FROM screenshot_items")
            .map_err(|e| e.to_string())?;
        let rows = stmt.query_map([], |r| r.get::<_, String>(0)).map_err(|e| e.to_string())?;
        for r in rows.flatten() {
            paths.push(r);
        }
    }
    conn.execute("DELETE FROM screenshot_items", []).map_err(|e| e.to_string())?;
    Ok(paths)
}

/// Read an image file and return a base64 data URL for the UI preview.
pub fn image_data_url(path: &str) -> Option<String> {
    let bytes = std::fs::read(path).ok()?;
    let ext = Path::new(path)
        .extension()
        .and_then(|e| e.to_str())
        .unwrap_or("png")
        .to_ascii_lowercase();
    let mime = match ext.as_str() {
        "bmp" => "image/bmp",
        "jpg" | "jpeg" => "image/jpeg",
        "gif" => "image/gif",
        "webp" => "image/webp",
        _ => "image/png",
    };
    Some(format!("data:{mime};base64,{}", B64.encode(&bytes)))
}

/// Receive the current clipboard image, save it as a PNG/BMP in the cache, and store it.
pub fn capture_clipboard(conn: &Connection, cache_dir: &Path, now: i64) -> Result<i64, String> {
    let mut cb = arboard::Clipboard::new().map_err(|e| e.to_string())?;
    let img = cb
        .get_image()
        .map_err(|_| "Clipboard không chứa ảnh. Hãy chụp màn hình (Win+Shift+S) rồi bấm Nhận.".to_string())?;
    let w = img.width as i64;
    let h = img.height as i64;
    if w <= 0 || h <= 0 {
        return Err("ảnh clipboard không hợp lệ".into());
    }
    let file = cache_dir.join(format!("shot_{now}.bmp"));
    ocr::write_rgba_as_bmp(&file, &img.bytes, w as u32, h as u32)?;
    add(conn, &file.to_string_lossy(), w, h, now)
}

/// Import an existing image file into the shelf (copied into the cache).
pub fn import_file(conn: &Connection, src: &str, cache_dir: &Path, now: i64) -> Result<i64, String> {
    let sp = Path::new(src);
    if !sp.is_file() {
        return Err("tệp không tồn tại".into());
    }
    let ext = sp
        .extension()
        .and_then(|e| e.to_str())
        .unwrap_or("png")
        .to_ascii_lowercase();
    let dst = cache_dir.join(format!("shot_{now}.{ext}"));
    std::fs::copy(sp, &dst).map_err(|e| e.to_string())?;
    add(conn, &dst.to_string_lossy(), 0, 0, now)
}

/// Run Windows OCR on a stored screenshot and persist the result.
pub fn run_ocr(conn: &Connection, id: i64, lang: &str) -> Result<String, String> {
    let path = get_path(conn, id)?.ok_or("screenshot not found")?;
    let text = ocr::ocr_file(&path, lang)?;
    set_ocr(conn, id, &text, lang)?;
    Ok(text)
}

pub fn available_languages() -> Vec<String> {
    ocr::available_languages()
}

#[cfg(test)]
mod tests {
    use super::*;

    fn conn() -> Connection {
        let c = Connection::open_in_memory().unwrap();
        c.execute_batch(
            "CREATE TABLE screenshot_items (
                id INTEGER PRIMARY KEY AUTOINCREMENT, path TEXT NOT NULL,
                width INTEGER, height INTEGER, created_at INTEGER,
                ocr_text TEXT, ocr_lang TEXT);",
        )
        .unwrap();
        c
    }

    #[test]
    fn crud_and_ocr_field() {
        let c = conn();
        let id = add(&c, "/x/a.png", 100, 50, 1).unwrap();
        assert_eq!(list(&c, 10).unwrap().len(), 1);
        set_ocr(&c, id, "hello", "en").unwrap();
        let it = &list(&c, 10).unwrap()[0];
        assert_eq!(it.ocr_text.as_deref(), Some("hello"));
        assert_eq!(it.ocr_lang.as_deref(), Some("en"));
        let removed = delete(&c, id).unwrap();
        assert_eq!(removed.as_deref(), Some("/x/a.png"));
        assert!(list(&c, 10).unwrap().is_empty());
    }

    #[test]
    fn clear_returns_paths() {
        let c = conn();
        add(&c, "/a.png", 1, 1, 1).unwrap();
        add(&c, "/b.png", 1, 1, 2).unwrap();
        let paths = clear(&c).unwrap();
        assert_eq!(paths.len(), 2);
        assert!(list(&c, 10).unwrap().is_empty());
    }

    #[test]
    fn bmp_encoder_writes_valid_header() {
        let dir = std::env::temp_dir().join(format!("nexora_shot_{}", std::process::id()));
        std::fs::create_dir_all(&dir).unwrap();
        let f = dir.join("t.bmp");
        let rgba = vec![255u8; 2 * 2 * 4]; // 2x2 image
        write_rgba_ok(&f, &rgba, 2, 2);
        let bytes = std::fs::read(&f).unwrap();
        assert_eq!(&bytes[0..2], b"BM");
        assert_eq!(&bytes[18..22], &2i32.to_le_bytes()); // width
        assert_eq!(&bytes[22..26], &2i32.to_le_bytes()); // height
        assert_eq!(&bytes[28..30], &32u16.to_le_bytes()); // bpp
        let _ = std::fs::remove_dir_all(&dir);
    }

    fn write_rgba_ok(path: &Path, rgba: &[u8], w: u32, h: u32) {
        crate::platform::windows::ocr::write_rgba_as_bmp(path, rgba, w, h).unwrap();
    }
}

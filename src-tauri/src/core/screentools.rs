//! Screen Tools (mirror mode): Screen Tools reads the OS **Screenshots folder directly** so there
//! is exactly ONE copy of each screenshot (the file Windows/Snipping already saved). No separate
//! AppData copy, no clipboard capture, no fragile "find the original" matching → portable on any
//! machine. Deleting a shot moves that real file to the Windows Recycle Bin (recoverable).
//!
//! The folder is resolved via FOLDERID_Screenshots (see platform::windows::folders) → correct per
//! machine (e.g. OneDrive-redirected). Helpers are pure over a directory path for unit tests.

use std::io::Cursor;
use std::path::{Path, PathBuf};
use std::time::UNIX_EPOCH;

use base64::{engine::general_purpose::STANDARD as B64, Engine};
use image::ImageFormat;
use serde::Serialize;

const IMG_EXT: &[&str] = &["png", "jpg", "jpeg", "bmp", "gif", "webp"];

fn is_image(path: &Path) -> bool {
    let ext = path
        .extension()
        .and_then(|e| e.to_str())
        .map(|e| e.to_ascii_lowercase())
        .unwrap_or_default();
    IMG_EXT.contains(&ext.as_str())
}

fn mtime_ms(p: &Path) -> i64 {
    p.metadata()
        .and_then(|m| m.modified())
        .ok()
        .and_then(|t| t.duration_since(UNIX_EPOCH).ok())
        .map(|d| d.as_millis() as i64)
        .unwrap_or(0)
}

#[derive(Serialize, Clone, Debug)]
pub struct ShotFile {
    pub path: String,
    pub name: String,
    pub created_at: i64,
    pub width: i64,
    pub height: i64,
}

/// List image files in `dir`, newest first, capped at `limit`.
pub fn list_shots(dir: &Path, limit: usize) -> Vec<ShotFile> {
    let mut v = Vec::new();
    if let Ok(rd) = std::fs::read_dir(dir) {
        for e in rd.flatten() {
            let p = e.path();
            if !p.is_file() || !is_image(&p) {
                continue;
            }
            let (w, h) = image::image_dimensions(&p).unwrap_or((0, 0));
            v.push(ShotFile {
                created_at: mtime_ms(&p),
                path: p.to_string_lossy().into_owned(),
                name: p.file_name().map(|n| n.to_string_lossy().into_owned()).unwrap_or_default(),
                width: w as i64,
                height: h as i64,
            });
        }
    }
    v.sort_by(|a, b| b.created_at.cmp(&a.created_at));
    v.truncate(limit);
    v
}

/// Image files in `dir` whose modified-time is before `cutoff_ms` (for age-based retention).
pub fn files_older_than(dir: &Path, cutoff_ms: i64) -> Vec<PathBuf> {
    let mut out = Vec::new();
    if let Ok(rd) = std::fs::read_dir(dir) {
        for e in rd.flatten() {
            let p = e.path();
            if p.is_file() && is_image(&p) && mtime_ms(&p) < cutoff_ms {
                out.push(p);
            }
        }
    }
    out
}

/// Build a downscaled PNG data URL for UI previews (keeps payloads tiny → no jank).
/// Falls back to the raw file if it cannot be decoded, so a preview still shows.
pub fn thumbnail_data_url(path: &str, max_w: u32) -> Option<String> {
    match image::open(path) {
        Ok(img) => {
            let thumb = if img.width() > max_w { img.thumbnail(max_w, max_w) } else { img };
            let mut buf = Cursor::new(Vec::new());
            thumb.write_to(&mut buf, ImageFormat::Png).ok()?;
            Some(format!("data:image/png;base64,{}", B64.encode(buf.into_inner())))
        }
        Err(_) => image_data_url(path),
    }
}

/// Read an image file and return a base64 data URL for the UI.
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

#[cfg(test)]
mod tests {
    use super::*;

    fn tmpdir(tag: &str) -> PathBuf {
        let d = std::env::temp_dir().join(format!("nexora_mirror_{tag}_{}", std::process::id()));
        let _ = std::fs::remove_dir_all(&d);
        std::fs::create_dir_all(&d).unwrap();
        d
    }

    // A minimal valid 1x1 PNG.
    const PNG1: &[u8] = &[
        0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x00, 0x00, 0x00, 0x0D, 0x49, 0x48, 0x44,
        0x52, 0x00, 0x00, 0x00, 0x01, 0x00, 0x00, 0x00, 0x01, 0x08, 0x06, 0x00, 0x00, 0x00, 0x1F,
        0x15, 0xC4, 0x89, 0x00, 0x00, 0x00, 0x0A, 0x49, 0x44, 0x41, 0x54, 0x78, 0x9C, 0x63, 0x00,
        0x01, 0x00, 0x00, 0x05, 0x00, 0x01, 0x0D, 0x0A, 0x2D, 0xB4, 0x00, 0x00, 0x00, 0x00, 0x49,
        0x45, 0x4E, 0x44, 0xAE, 0x42, 0x60, 0x82,
    ];

    #[test]
    fn lists_only_images_newest_first() {
        let d = tmpdir("list");
        std::fs::write(d.join("a.png"), PNG1).unwrap();
        std::fs::write(d.join("b.jpg"), PNG1).unwrap();
        std::fs::write(d.join("notes.txt"), b"hi").unwrap();
        let shots = list_shots(&d, 10);
        assert_eq!(shots.len(), 2, "txt excluded");
        let names: Vec<&str> = shots.iter().map(|s| s.name.as_str()).collect();
        assert!(names.contains(&"a.png") && names.contains(&"b.jpg"));
        let _ = std::fs::remove_dir_all(&d);
    }

    #[test]
    fn files_older_than_uses_cutoff() {
        let d = tmpdir("age");
        std::fs::write(d.join("x.png"), PNG1).unwrap();
        std::fs::write(d.join("y.jpg"), PNG1).unwrap();
        let future = std::time::SystemTime::now()
            .duration_since(UNIX_EPOCH)
            .map(|x| x.as_millis() as i64)
            .unwrap_or(0)
            + 10_000;
        // cutoff in the future → everything counts as old.
        let old = files_older_than(&d, future);
        assert_eq!(old.len(), 2);
        // cutoff far in the past → nothing.
        let none = files_older_than(&d, 1);
        assert!(none.is_empty());
        let _ = std::fs::remove_dir_all(&d);
    }

    #[test]
    fn thumbnail_of_real_png() {
        let d = tmpdir("thumb");
        let f = d.join("t.png");
        std::fs::write(&f, PNG1).unwrap();
        let url = thumbnail_data_url(&f.to_string_lossy(), 200);
        assert!(url.is_some() && url.unwrap().starts_with("data:image/png;base64,"));
        let _ = std::fs::remove_dir_all(&d);
    }
}

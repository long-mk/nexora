//! Windows known-folder helpers.
//!
//! Resolves the OS *default* screenshots folder so promoted images land where the user's
//! Snipping Tool / Win+Shift+S already save (and where Photos indexes), not in an app folder.

use std::path::PathBuf;

use windows::Win32::Foundation::HANDLE;
use windows::Win32::System::Com::CoTaskMemFree;
use windows::Win32::UI::Shell::{SHGetKnownFolderPath, FOLDERID_Screenshots, KNOWN_FOLDER_FLAG};

/// The user's default Screenshots folder (respects a relocated known folder). Falls back to
/// `%USERPROFILE%\Pictures\Screenshots`, then `None`.
pub fn default_screenshots_dir() -> Option<PathBuf> {
    let via_known = unsafe {
        let pw = SHGetKnownFolderPath(&FOLDERID_Screenshots, KNOWN_FOLDER_FLAG(0), HANDLE(0)).ok()?;
        if pw.is_null() {
            return None;
        }
        let s = pw.to_string().ok()?;
        CoTaskMemFree(Some(pw.0 as *const core::ffi::c_void));
        s
    };
    let p = PathBuf::from(&via_known);
    if !via_known.is_empty() && p.is_absolute() {
        return Some(p);
    }
    std::env::var_os("USERPROFILE")
        .map(PathBuf::from)
        .map(|home| home.join("Pictures").join("Screenshots"))
}

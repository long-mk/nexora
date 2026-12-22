//! Move a file to the Windows Recycle Bin (recoverable) instead of permanently deleting it.
//! In mirror mode Screen Tools deletes the actual file, so this is the safe delete path.

use windows::core::PCWSTR;
use windows::Win32::Foundation::{BOOL, HWND};
use windows::Win32::UI::Shell::{FO_DELETE, SHFileOperationW, SHFILEOPSTRUCTW};

/// SHFileOperationW needs a double-NUL-terminated wide string for pFrom.
fn to_wide_double_null(s: &str) -> Vec<u16> {
    let mut v: Vec<u16> = s.encode_utf16().collect();
    v.push(0);
    v.push(0);
    v
}

const FOF_SILENT: u16 = 0x0004;
const FOF_ALLOWUNDO: u16 = 0x0040;
const FOF_NOCONFIRMATION: u16 = 0x0100;
const FOF_NOERRORUI: u16 = 0x0400;

/// Move `path` to the Recycle Bin. Ok on success (including "already gone"); Err leaves it.
pub fn recycle_file(path: &str) -> Result<(), String> {
    let from = to_wide_double_null(path);
    let empty = [0u16, 0];
    let mut op = SHFILEOPSTRUCTW {
        hwnd: HWND::default(),
        wFunc: FO_DELETE,
        pFrom: PCWSTR(from.as_ptr()),
        pTo: PCWSTR(empty.as_ptr()),
        fFlags: FOF_SILENT | FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_NOERRORUI,
        fAnyOperationsAborted: BOOL(0),
        hNameMappings: std::ptr::null_mut(),
        lpszProgressTitle: PCWSTR(empty.as_ptr()),
    };
    // SAFETY: `from` and `empty` outlive the call; the struct holds valid pointers.
    let code = unsafe { SHFileOperationW(&mut op) };
    if code == 0 || code == 124 {
        Ok(())
    } else {
        Err(format!("recycle failed (code {code})"))
    }
}

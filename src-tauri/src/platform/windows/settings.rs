//! Open Windows Settings pages via `ms-settings:` URIs.
//!
//! Used as the honest fallback for controls NEXORA cannot safely drive programmatically
//! (brightness, night light, audio-device switching). Only a fixed allowlist of pages is
//! accepted, launched through `explorer.exe` with a validated URI — no arbitrary command
//! execution (plan §8).

/// Map a stable page id to an `ms-settings:` URI. Unknown ids are rejected.
pub fn resolve(page: &str) -> Option<&'static str> {
    Some(match page {
        "sound" => "ms-settings:sound",
        "display" => "ms-settings:display",
        "nightlight" => "ms-settings:display", // Night light lives under Display
        "notifications" => "ms-settings:notifications",
        "network" => "ms-settings:network",
        "bluetooth" => "ms-settings:bluetooth",
        "power" => "ms-settings:power",
        "privacy" => "ms-settings:privacy",
        "date-time" => "ms-settings:datetime",
        _ => return None,
    })
}

#[cfg(windows)]
pub fn open_settings_page(page: &str) -> Result<(), String> {
    use std::os::windows::process::CommandExt;
    use std::process::Command;

    const CREATE_NO_WINDOW: u32 = 0x0800_0000;
    let uri = resolve(page).ok_or_else(|| format!("unknown settings page: {page}"))?;

    Command::new("explorer.exe")
        .arg(uri)
        .creation_flags(CREATE_NO_WINDOW)
        .spawn()
        .map_err(|e| format!("failed to open Settings: {e}"))?;
    Ok(())
}

#[cfg(not(windows))]
pub fn open_settings_page(page: &str) -> Result<(), String> {
    Err(format!(
        "opening Settings pages is only supported on Windows (requested: {page})"
    ))
}

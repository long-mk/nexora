//! Hardware HUD (Phase 4).
//!
//! Reports only what the OS genuinely exposes (plan §4.10, §8): battery (Windows power
//! API), audio devices (cpal), displays (Tauri monitors), disks + network interfaces
//! (sysinfo). USB / Bluetooth / controller battery are NOT enumerated here because a
//! reliable, safe cross-machine API is not available — the UI states that plainly rather
//! than inventing devices or percentages.

use serde::Serialize;
use sysinfo::{Disks, Networks};
use tauri::AppHandle;

use crate::core::metrics::battery_info;

#[derive(Serialize, Clone, Debug)]
pub struct AudioDevice {
    pub name: String,
    pub input: bool,
    pub output: bool,
}

#[derive(Serialize, Clone, Debug)]
pub struct DisplayInfo {
    pub name: String,
    pub width: u32,
    pub height: u32,
    pub scale: f64,
    pub primary: bool,
}

#[derive(Serialize, Clone, Debug)]
pub struct DiskInfo {
    pub mount: String,
    pub total_bytes: u64,
    pub available_bytes: u64,
}

#[derive(Serialize, Clone, Debug)]
pub struct NetIf {
    pub name: String,
}

#[derive(Serialize, Clone, Debug)]
pub struct HardwareInfo {
    pub battery: crate::core::metrics::BatteryInfo,
    pub audio: Vec<AudioDevice>,
    pub displays: Vec<DisplayInfo>,
    pub disks: Vec<DiskInfo>,
    pub network: Vec<NetIf>,
    /// Honest statement about what is intentionally not enumerated.
    pub usb_bluetooth: String,
}

pub fn audio_devices() -> Vec<AudioDevice> {
    use cpal::traits::{DeviceTrait, HostTrait};
    let host = cpal::default_host();
    let mut out = Vec::new();
    if let Ok(devices) = host.devices() {
        for dev in devices {
            let name = dev
                .description()
                .map(|d| d.name().to_string())
                .unwrap_or_else(|_| "Unknown device".into());
            let output = dev
                .supported_output_configs()
                .map(|mut c| c.next().is_some())
                .unwrap_or(false);
            let input = dev
                .supported_input_configs()
                .map(|mut c| c.next().is_some())
                .unwrap_or(false);
            out.push(AudioDevice { name, input, output });
        }
    }
    out
}

pub fn displays(app: &AppHandle) -> Vec<DisplayInfo> {
    let primary = app.primary_monitor().ok().flatten();
    app.available_monitors()
        .unwrap_or_default()
        .into_iter()
        .map(|m| {
            let size = m.size();
            let is_primary = primary
                .as_ref()
                .map(|p| p.position() == m.position() && p.size() == m.size())
                .unwrap_or(false);
            DisplayInfo {
                name: m
                    .name()
                    .map(|s| s.to_string())
                    .unwrap_or_else(|| "Display".into()),
                width: size.width,
                height: size.height,
                scale: m.scale_factor(),
                primary: is_primary,
            }
        })
        .collect()
}

pub fn disks() -> Vec<DiskInfo> {
    Disks::new_with_refreshed_list()
        .iter()
        .map(|d| DiskInfo {
            mount: d.mount_point().to_string_lossy().to_string(),
            total_bytes: d.total_space(),
            available_bytes: d.available_space(),
        })
        .collect()
}

pub fn network_interfaces() -> Vec<NetIf> {
    Networks::new_with_refreshed_list()
        .iter()
        .map(|(name, _)| NetIf { name: name.clone() })
        .collect()
}

pub fn summarize(app: &AppHandle) -> HardwareInfo {
    HardwareInfo {
        battery: battery_info(),
        audio: audio_devices(),
        displays: displays(app),
        disks: disks(),
        network: network_interfaces(),
        usb_bluetooth: "Chưa liệt kê USB/Bluetooth/điều khiển — cần API đáng tin; NEXORA không đoán thiết bị.".to_string(),
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn audio_enumeration_does_not_panic() {
        // On a headless/CI box there may be no devices; that is a valid empty result,
        // never a fabricated one.
        let devs = audio_devices();
        for d in &devs {
            assert!(!d.name.is_empty());
        }
    }

    #[test]
    fn disks_and_network_are_real_or_empty() {
        let d = disks();
        // If any disk is reported, totals must be sane (>= available).
        for x in &d {
            assert!(x.total_bytes >= x.available_bytes, "disk total < available");
        }
        let _ = network_interfaces();
    }
}

//! Real system metrics via the `sysinfo` crate (+ Windows power API for battery).
//!
//! Honesty rule (plan §4.3, §8): every number here comes from a real OS call. Anything
//! the OS does not expose is reported as absent (`None` / `has_battery:false`), never
//! invented. A single background sampler feeds both the event bus (live Island/Dashboard)
//! and a cached snapshot for on-demand IPC.

use std::sync::{Arc, Mutex};
use std::time::{Duration, Instant};

use serde::Serialize;
use sysinfo::{Disks, Networks, System};
use tauri::{AppHandle, Emitter};

use crate::core::event_bus as bus;

#[derive(Serialize, Clone, Debug)]
pub struct BatteryInfo {
    pub has_battery: bool,
    pub percent: Option<u8>,
    pub charging: bool,
}

#[derive(Serialize, Clone, Debug)]
pub struct SystemMetrics {
    pub cpu_percent: f32,
    pub mem_total_bytes: u64,
    pub mem_used_bytes: u64,
    pub disk_total_bytes: u64,
    pub disk_avail_bytes: u64,
    pub net_down_bps: f64,
    pub net_up_bps: f64,
    pub battery: BatteryInfo,
    pub sample_unix_ms: u64,
}

/// Shared latest snapshot (for the `get_system_metrics` command) + event emitter.
pub type MetricsCache = Arc<Mutex<Option<SystemMetrics>>>;

/// Runtime switch so the sampler only runs when the System module is enabled — avoids
/// wasteful polling (plan §4.3).
pub struct MetricsCtl {
    pub enabled: std::sync::atomic::AtomicBool,
}

/// Start the background sampler. Samples every ~1.5 s and emits `system://metrics-updated`.
pub fn spawn(app: AppHandle, cache: MetricsCache, ctl: Arc<MetricsCtl>) {
    std::thread::spawn(move || {
        use std::sync::atomic::Ordering;
        let mut sys = System::new();
        sys.refresh_cpu_usage();
        sys.refresh_memory();
        let mut networks = Networks::new_with_refreshed_list();
        let mut disks = Disks::new_with_refreshed_list();
        let mut last = Instant::now();

        loop {
            std::thread::sleep(Duration::from_millis(1500));
            // Idle cheaply when the System module is off (no OS sampling, no event).
            if !ctl.enabled.load(Ordering::Relaxed) {
                last = Instant::now();
                continue;
            }
            let elapsed = last.elapsed().as_secs_f64().max(0.001);
            last = Instant::now();

            sys.refresh_cpu_usage();
            sys.refresh_memory();
            networks.refresh(true);
            disks.refresh(true);

            let mut net_down = 0u64;
            let mut net_up = 0u64;
            for (_name, data) in networks.iter() {
                net_down += data.received();
                net_up += data.transmitted();
            }

            let mut disk_total = 0u64;
            let mut disk_avail = 0u64;
            for d in disks.iter() {
                disk_total += d.total_space();
                disk_avail += d.available_space();
            }

            let metrics = SystemMetrics {
                cpu_percent: sys.global_cpu_usage(),
                mem_total_bytes: sys.total_memory(),
                mem_used_bytes: sys.used_memory(),
                disk_total_bytes: disk_total,
                disk_avail_bytes: disk_avail,
                net_down_bps: net_down as f64 / elapsed,
                net_up_bps: net_up as f64 / elapsed,
                battery: battery_info(),
                sample_unix_ms: crate::now_unix_ms(),
            };

            if let Ok(mut g) = cache.lock() {
                *g = Some(metrics.clone());
            }
            let _ = app.emit(bus::METRICS_UPDATED, &metrics);
        }
    });
}

/// Battery via the OS. Windows uses GetSystemPowerStatus; other platforms report
/// "no battery" rather than guessing a value.
#[cfg(windows)]
pub(crate) fn battery_info() -> BatteryInfo {
    use windows::Win32::System::Power::{GetSystemPowerStatus, SYSTEM_POWER_STATUS};

    let mut st = SYSTEM_POWER_STATUS::default();
    // SAFETY: passing a valid pointer to a stack struct; the API only writes to it.
    // windows 0.57 returns Result<()> (BOOL wrapped).
    if unsafe { GetSystemPowerStatus(&mut st) }.is_err() {
        return BatteryInfo {
            has_battery: false,
            percent: None,
            charging: false,
        };
    }

    // BatteryFlag bit 0x80 => "no system battery"; 0xFF => unknown status.
    let has_battery = (st.BatteryFlag & 0x80) == 0 && st.BatteryFlag != 0xFF;
    // BatteryLifePercent is 0..=100, or 255 when unknown.
    let percent = if st.BatteryLifePercent <= 100 {
        Some(st.BatteryLifePercent)
    } else {
        None
    };
    // ACLineStatus: 1 == online (plugged in).
    let charging = st.ACLineStatus == 1;

    BatteryInfo {
        has_battery,
        percent,
        charging,
    }
}

#[cfg(not(windows))]
pub(crate) fn battery_info() -> BatteryInfo {
    BatteryInfo {
        has_battery: false,
        percent: None,
        charging: false,
    }
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn metrics_are_real_and_in_range() {
        let mut sys = System::new();
        sys.refresh_cpu_usage();
        sys.refresh_memory();
        std::thread::sleep(Duration::from_millis(150));
        sys.refresh_cpu_usage();
        sys.refresh_memory();

        let cpu = sys.global_cpu_usage();
        let total = sys.total_memory();
        let used = sys.used_memory();
        assert!(
            (0.0..=100.0).contains(&cpu),
            "cpu% out of range: {cpu}"
        );
        assert!(total > 0, "total memory should be > 0");
        assert!(used <= total, "used memory exceeded total");

        let b = battery_info();
        if let Some(p) = b.percent {
            assert!(p <= 100, "battery percent out of range: {p}");
        }
        // Print real values so `cargo test --nocapture` shows live OS data.
        println!(
            "REAL: cpu={cpu:.1}% mem={}/{} battery={:?}",
            used, total, b
        );
    }
}

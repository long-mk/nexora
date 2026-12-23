//! NEXORA native core (Rust) exposed to the WPF UI through a small, stable C ABI.
//!
//! Step 1 of the WPF migration: prove the interop + provide the primitives the Island shell needs
//! (version, clock, CPU). The heavier logic (metrics, WASAPI, clipboard, SMTC, SQLite) migrates
//! here in later steps. All functions are `extern "C"` and panic-safe (never unwind across the FFI
//! boundary).

use std::ffi::{c_char, CStr, CString};
use std::sync::{Mutex, OnceLock};
use std::time::{SystemTime, UNIX_EPOCH};

use serde_json::{json, Value};
use sysinfo::{Disks, System};

mod db;

/// ABI version — bump when the C interface changes incompatibly.
#[no_mangle]
pub extern "C" fn nexora_abi_version() -> u32 {
    1
}

/// Static version string (do not free — owned by the library).
static VERSION: &[u8] = b"1.0.0\0";

#[no_mangle]
pub extern "C" fn nexora_version() -> *const c_char {
    VERSION.as_ptr() as *const c_char
}

/// Current Unix time in milliseconds (drives the Island clock).
#[no_mangle]
pub extern "C" fn nexora_now_unix_ms() -> u64 {
    SystemTime::now()
        .duration_since(UNIX_EPOCH)
        .map(|d| d.as_millis() as u64)
        .unwrap_or(0)
}

fn system() -> &'static Mutex<System> {
    static SYS: OnceLock<Mutex<System>> = OnceLock::new();
    SYS.get_or_init(|| {
        let mut s = System::new();
        s.refresh_cpu_usage();
        Mutex::new(s)
    })
}

/// Global CPU usage percent (0..100). First call may return ~0 until a second sample.
#[no_mangle]
pub extern "C" fn nexora_cpu_percent() -> f32 {
    let mut guard = match system().lock() {
        Ok(g) => g,
        Err(_) => return 0.0,
    };
    guard.refresh_cpu_usage();
    guard.global_cpu_usage()
}

/// Fixed-layout metrics snapshot shared with the C# side.
#[repr(C)]
pub struct NexoraMetrics {
    pub cpu: f32,
    pub mem_total: u64,
    pub mem_used: u64,
    pub has_battery: u8,
    pub battery_percent: u8,
    pub charging: u8,
    pub uptime_secs: u64,
}

/// Fill `out` with real system metrics. Returns 1 on success, 0 on failure (null/poison).
///
/// # Safety
/// `out` must be a valid pointer to a `NexoraMetrics` (or null, which returns 0).
#[no_mangle]
pub unsafe extern "C" fn nexora_get_metrics(out: *mut NexoraMetrics) -> u32 {
    if out.is_null() {
        return 0;
    }
    let mut guard = match system().lock() {
        Ok(g) => g,
        Err(_) => return 0,
    };
    guard.refresh_cpu_usage();
    guard.refresh_memory();
    let (has, pct, chg) = battery();
    *out = NexoraMetrics {
        cpu: guard.global_cpu_usage(),
        mem_total: guard.total_memory(),
        mem_used: guard.used_memory(),
        has_battery: has,
        battery_percent: pct,
        charging: chg,
        uptime_secs: uptime_secs(),
    };
    1
}

#[cfg(windows)]
fn uptime_secs() -> u64 {
    use windows::Win32::System::SystemInformation::GetTickCount64;
    unsafe { GetTickCount64() / 1000 }
}

#[cfg(not(windows))]
fn uptime_secs() -> u64 {
    0
}

#[cfg(windows)]
fn battery() -> (u8, u8, u8) {
    use windows::Win32::System::Power::{GetSystemPowerStatus, SYSTEM_POWER_STATUS};
    let mut s = SYSTEM_POWER_STATUS::default();
    if unsafe { GetSystemPowerStatus(&mut s) }.is_ok() {
        let flags = s.BatteryFlag; // bit7(128)=no system battery, bit3(8)=charging
        let has = if flags & 128 != 0 { 0u8 } else { 1u8 };
        let life = s.BatteryLifePercent; // 0..100, 255 = unknown
        let pct = if life == 255 { 0u8 } else { life };
        let chg = if flags & 8 != 0 { 1u8 } else { 0u8 };
        (has, pct, chg)
    } else {
        (0, 0, 0)
    }
}

#[cfg(not(windows))]
fn battery() -> (u8, u8, u8) {
    (0, 0, 0)
}

/// Free a CString previously returned by the library (round-trip string demo).
///
/// # Safety
/// `ptr` must be a pointer returned by `nexora_echo`, or null.
#[no_mangle]
pub unsafe extern "C" fn nexora_free_string(ptr: *mut c_char) {
    if !ptr.is_null() {
        drop(CString::from_raw(ptr));
    }
}

/// Copy a UTF-8 input into an owned C string (caller frees with `nexora_free_string`).
/// Returns null on invalid UTF-8.
///
/// # Safety
/// `input` must be a valid, null-terminated C string or null.
#[no_mangle]
pub unsafe extern "C" fn nexora_echo(input: *const c_char) -> *mut c_char {
    if input.is_null() {
        return std::ptr::null_mut();
    }
    match CStr::from_ptr(input).to_str() {
        Ok(s) => CString::new(format!("echo:{}", s)).map(CString::into_raw).unwrap_or(std::ptr::null_mut()),
        Err(_) => std::ptr::null_mut(),
    }
}

/// Open + migrate the SQLite DB at `path`. Returns 1 on success, 0 on error.
///
/// # Safety
/// `path` must be a valid null-terminated UTF-8 C string or null.
#[no_mangle]
pub unsafe extern "C" fn nexora_init(path: *const c_char) -> u32 {
    if path.is_null() {
        return 0;
    }
    match CStr::from_ptr(path).to_str() {
        Ok(p) => match db::init(p) {
            Ok(_) => 1,
            Err(_) => 0,
        },
        Err(_) => 0,
    }
}

/// JSON RPC: dispatch `op` with `arg_json`, return a JSON string (caller frees via
/// `nexora_free_string`). Errors return `{"error": "..."}`.
///
/// # Safety
/// `op` must be a valid C string; `arg_json` a valid C string or null.
#[no_mangle]
pub unsafe extern "C" fn nexora_call(op: *const c_char, arg_json: *const c_char) -> *mut c_char {
    if op.is_null() {
        return to_c(json!({ "error": "op null" }));
    }
    let op = CStr::from_ptr(op).to_string_lossy().to_string();
    let arg: Value = if arg_json.is_null() {
        json!({})
    } else {
        match serde_json::from_str(&CStr::from_ptr(arg_json).to_string_lossy()) {
            Ok(v) => v,
            Err(_) => return to_c(json!({ "error": "bad json arg" })),
        }
    };
    let result = route(&op, &arg);
    match result {
        Ok(v) => to_c(v),
        Err(e) => to_c(json!({ "error": e })),
    }
}

fn route(op: &str, arg: &Value) -> Result<Value, String> {
    if op == "metrics.get" {
        let mut m = NexoraMetrics {
            cpu: 0.0,
            mem_total: 0,
            mem_used: 0,
            has_battery: 0,
            battery_percent: 0,
            charging: 0,
            uptime_secs: 0,
        };
        if unsafe { nexora_get_metrics(&mut m) } == 1 {
            return Ok(json!({
                "cpu": m.cpu,
                "memTotal": m.mem_total,
                "memUsed": m.mem_used,
                "hasBattery": m.has_battery != 0,
                "batteryPercent": m.battery_percent,
                "charging": m.charging != 0,
                "uptimeSecs": m.uptime_secs,
            }));
        }
        return Err("metrics failed".into());
    }
    if op == "hardware.info" {
        return Ok(hardware_info());
    }
    db::call(op, arg)
}

fn hardware_info() -> Value {
    let mut sys = System::new();
    sys.refresh_cpu_usage();
    sys.refresh_memory();
    let cpus = sys.cpus();
    let brand = cpus.first().map(|c| c.brand().to_string()).unwrap_or_default();
    let vendor = cpus.first().map(|c| c.vendor_id().to_string()).unwrap_or_default();
    let freq = cpus.first().map(|c| c.frequency()).unwrap_or(0);
    let logical = cpus.len();
    let physical = sys.physical_core_count().unwrap_or(0);
    let arch = System::cpu_arch();
    let os_name = System::name().map(|s| s.to_string()).unwrap_or_default();
    let os_ver = System::os_version().map(|s| s.to_string()).unwrap_or_default();
    let host = System::host_name().map(|s| s.to_string()).unwrap_or_default();
    let disks: Vec<Value> = Disks::new_with_refreshed_list()
        .iter()
        .map(|d| {
            json!({
                "name": d.name().to_string_lossy().to_string(),
                "mount": d.mount_point().to_string_lossy().to_string(),
                "fs": d.file_system().to_string_lossy().to_string(),
                "total": d.total_space(),
                "free": d.available_space(),
            })
        })
        .collect();
    json!({
        "cpuBrand": brand, "cpuVendor": vendor, "cpuFreqMhz": freq,
        "logicalCores": logical, "physicalCores": physical,
        "cpuArch": arch, "osName": os_name, "osVersion": os_ver, "hostname": host,
        "memTotal": sys.total_memory(), "memUsed": sys.used_memory(),
        "disks": disks,
    })
}

fn to_c(v: Value) -> *mut c_char {
    CString::new(v.to_string()).map(CString::into_raw).unwrap_or(std::ptr::null_mut())
}

#[cfg(test)]
mod tests {
    use super::*;

    #[test]
    fn abi_and_clock() {
        assert_eq!(nexora_abi_version(), 1);
        assert!(nexora_now_unix_ms() > 1_700_000_000_000);
    }

    #[test]
    fn version_is_valid_cstr() {
        let p = nexora_version();
        assert!(!p.is_null());
        let s = unsafe { CStr::from_ptr(p) }.to_str().unwrap();
        assert!(!s.is_empty());
        assert!(s.chars().next().unwrap().is_ascii_digit(), "version should start with a digit: {s}");
    }

    #[test]
    fn metrics_real() {
        let mut m = NexoraMetrics {
            cpu: 0.0,
            mem_total: 0,
            mem_used: 0,
            has_battery: 0,
            battery_percent: 0,
            charging: 0,
            uptime_secs: 0,
        };
        let ok = unsafe { nexora_get_metrics(&mut m) };
        assert_eq!(ok, 1);
        assert!(m.mem_total > 0, "total memory should be real");
        assert!(m.uptime_secs > 0, "uptime should be real");
        println!("REAL metrics cpu={:.1} mem={}/{}MB", m.cpu, m.mem_used / 1048576, m.mem_total / 1048576);
    }

    #[test]
    fn hardware_real() {
        let h = hardware_info();
        assert!(h["logicalCores"].as_u64().unwrap() > 0, "logical cores should be real");
        assert!(h["memTotal"].as_u64().unwrap() > 0, "memory should be real");
        assert!(!h["cpuBrand"].as_str().unwrap().is_empty(), "cpu brand should be real");
        println!("REAL hardware {} / {} cores / {} disks",
            h["cpuBrand"].as_str().unwrap(), h["logicalCores"].as_u64().unwrap(),
            h["disks"].as_array().unwrap().len());
    }
}

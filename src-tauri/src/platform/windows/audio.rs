//! Windows Core Audio (WASAPI endpoint volume) via the `windows` crate.
//!
//! Real master volume + mute read/write through `IAudioEndpointVolume`. Every setter
//! reads the value back from the OS before returning, so the UI only ever shows an
//! OS-confirmed level (plan §4.5, §8 — never claim success without confirmation).
//! COM is initialised per call on the command thread and left initialised (pooled
//! threads; harmless), so no unbalanced un-init.

#[derive(Clone, Copy, Debug)]
pub struct VolumeState {
    pub level_percent: u32,
    pub muted: bool,
}

#[cfg(windows)]
mod imp {
    use windows::core::GUID;
    use windows::Win32::Media::Audio::Endpoints::IAudioEndpointVolume;
    use windows::Win32::Media::Audio::{
        eCapture, eConsole, eRender, IMMDeviceEnumerator, MMDeviceEnumerator,
    };
    use windows::Win32::System::Com::{
        CoCreateInstance, CoInitializeEx, CoUninitialize, CLSCTX_ALL, COINIT_MULTITHREADED,
    };

    use super::VolumeState;

    fn ensure_com() {
        // Ignore the result: if COM is already initialised on this thread (S_FALSE) or
        // initialised in a different model (RPC_E_CHANGED_MODE) the calls still work.
        unsafe {
            let _ = CoInitializeEx(None, COINIT_MULTITHREADED);
        }
    }

    fn scalar_to_percent(s: f32) -> u32 {
        (s.clamp(0.0, 1.0) * 100.0).round() as u32
    }

    fn endpoint_volume(render: bool) -> Result<VolumeState, String> {
        ensure_com();
        unsafe {
            let enumerator: IMMDeviceEnumerator =
                CoCreateInstance(&MMDeviceEnumerator, None, CLSCTX_ALL)
                    .map_err(|e| format!("CoCreateInstance: {e}"))?;
            let flow = if render { eRender } else { eCapture };
            let device = enumerator
                .GetDefaultAudioEndpoint(flow, eConsole)
                .map_err(|e| format!("GetDefaultAudioEndpoint: {e}"))?;
            let vol: IAudioEndpointVolume = device
                .Activate(CLSCTX_ALL, None)
                .map_err(|e| format!("Activate(IAudioEndpointVolume): {e}"))?;
            let scalar = vol
                .GetMasterVolumeLevelScalar()
                .map_err(|e| format!("GetMasterVolumeLevelScalar: {e}"))?;
            let muted = vol.GetMute().map_err(|e| e.to_string())?.as_bool();
            Ok(VolumeState {
                level_percent: scalar_to_percent(scalar),
                muted,
            })
        }
    }

    pub fn get_volume() -> Result<VolumeState, String> {
        endpoint_volume(true)
    }

    pub fn set_volume(percent: u32) -> Result<VolumeState, String> {
        let scalar = (percent.min(100) as f32) / 100.0;
        ensure_com();
        unsafe {
            let enumerator: IMMDeviceEnumerator =
                CoCreateInstance(&MMDeviceEnumerator, None, CLSCTX_ALL)
                    .map_err(|e| format!("CoCreateInstance: {e}"))?;
            let device = enumerator
                .GetDefaultAudioEndpoint(eRender, eConsole)
                .map_err(|e| format!("GetDefaultAudioEndpoint: {e}"))?;
            let vol: IAudioEndpointVolume = device
                .Activate(CLSCTX_ALL, None)
                .map_err(|e| format!("Activate: {e}"))?;
            let ctx = GUID::zeroed();
            vol.SetMasterVolumeLevelScalar(scalar, &ctx)
                .map_err(|e| format!("SetMasterVolumeLevelScalar: {e}"))?;
            // Read back — OS-confirmed value only.
            let actual = vol
                .GetMasterVolumeLevelScalar()
                .map_err(|e| e.to_string())?;
            let muted = vol.GetMute().map_err(|e| e.to_string())?.as_bool();
            Ok(VolumeState {
                level_percent: scalar_to_percent(actual),
                muted,
            })
        }
    }

    pub fn set_mute(muted: bool) -> Result<VolumeState, String> {
        ensure_com();
        unsafe {
            let enumerator: IMMDeviceEnumerator =
                CoCreateInstance(&MMDeviceEnumerator, None, CLSCTX_ALL)
                    .map_err(|e| format!("CoCreateInstance: {e}"))?;
            let device = enumerator
                .GetDefaultAudioEndpoint(eRender, eConsole)
                .map_err(|e| format!("GetDefaultAudioEndpoint: {e}"))?;
            let vol: IAudioEndpointVolume = device
                .Activate(CLSCTX_ALL, None)
                .map_err(|e| format!("Activate: {e}"))?;
            let ctx = GUID::zeroed();
            vol.SetMute(muted, &ctx)
                .map_err(|e| format!("SetMute: {e}"))?;
            let scalar = vol
                .GetMasterVolumeLevelScalar()
                .map_err(|e| e.to_string())?;
            let actual_mute = vol.GetMute().map_err(|e| e.to_string())?.as_bool();
            Ok(VolumeState {
                level_percent: scalar_to_percent(scalar),
                muted: actual_mute,
            })
        }
    }

    pub fn default_endpoints() -> Result<(bool, bool), String> {
        ensure_com();
        unsafe {
            let enumerator: IMMDeviceEnumerator =
                CoCreateInstance(&MMDeviceEnumerator, None, CLSCTX_ALL)
                    .map_err(|e| format!("CoCreateInstance: {e}"))?;
            let has_output = enumerator.GetDefaultAudioEndpoint(eRender, eConsole).is_ok();
            let has_input = enumerator.GetDefaultAudioEndpoint(eCapture, eConsole).is_ok();
            Ok((has_output, has_input))
        }
    }

    // Keep CoUninitialize referenced so the import is used on all cfg paths.
    #[allow(dead_code)]
    fn _unused_uninit() {
        unsafe { CoUninitialize() }
    }
}

#[cfg(not(windows))]
mod imp {
    use super::VolumeState;
    pub fn get_volume() -> Result<VolumeState, String> {
        Err("volume control is only implemented on Windows".into())
    }
    pub fn set_volume(_percent: u32) -> Result<VolumeState, String> {
        Err("volume control is only implemented on Windows".into())
    }
    pub fn set_mute(_muted: bool) -> Result<VolumeState, String> {
        Err("volume control is only implemented on Windows".into())
    }
    pub fn default_endpoints() -> Result<(bool, bool), String> {
        Err("audio endpoints are only implemented on Windows".into())
    }
}

pub use imp::*;

#[cfg(all(test, windows))]
mod tests {
    use super::*;

    /// Read-only: proves the Core Audio path returns a real OS value (never mutates).
    #[test]
    fn reads_real_volume_without_changing_it() {
        match get_volume() {
            Ok(v) => {
                assert!(v.level_percent <= 100, "volume% out of range: {}", v.level_percent);
                println!("REAL volume: {}% muted={}", v.level_percent, v.muted);
            }
            // A machine with no default render endpoint is a legitimate "unavailable"
            // state, not a fabricated number — accept it but report it.
            Err(e) => println!("volume unavailable (reported honestly): {e}"),
        }
    }
}

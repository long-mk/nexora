using System;
using NAudio.CoreAudioApi;

namespace Nexora.App;

/// Real Windows system master volume via WASAPI (IAudioEndpointVolume via NAudio).
/// Unlike legacy winmm waveOutSetVolume (which only scales this process on Vista+), this
/// reads and controls the actual default render endpoint volume and mute state.
public static class VolumeService
{
    private static MMDevice? DefaultRenderDevice(MMDeviceEnumerator en)
    {
        try { return en.GetDefaultAudioEndpoint(DataFlow.Render, Role.Multimedia); }
        catch { return null; }
    }

    /// System master volume 0..100, or -1 if unavailable.
    public static int GetVolume()
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            using var dev = DefaultRenderDevice(en);
            if (dev is null) return -1;
            return (int)Math.Round(dev.AudioEndpointVolume.MasterVolumeLevelScalar * 100f);
        }
        catch { return -1; }
    }

    public static bool SetVolume(int pct)
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            using var dev = DefaultRenderDevice(en);
            if (dev is null) return false;
            dev.AudioEndpointVolume.MasterVolumeLevelScalar = Math.Clamp(pct, 0, 100) / 100f;
            return true;
        }
        catch { return false; }
    }

    /// Toggle system master mute.
    public static void ToggleMute()
    {
        try
        {
            using var en = new MMDeviceEnumerator();
            using var dev = DefaultRenderDevice(en);
            if (dev is null) return;
            dev.AudioEndpointVolume.Mute = !dev.AudioEndpointVolume.Mute;
        }
        catch { /* best-effort */ }
    }
}

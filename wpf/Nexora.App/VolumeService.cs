using System;
using System.Runtime.InteropServices;

namespace Nexora.App;

/// System master volume via winmm (waveOutGetVolume/SetVolume) — reliable absolute read/write.
/// Mute via the VK_VOLUME_MUTE media key (SendInput). No Core Audio COM needed.
public static class VolumeService
{
    [DllImport("winmm.dll")] private static extern int waveOutGetVolume(IntPtr hwo, out uint dwVolume);
    [DllImport("winmm.dll")] private static extern int waveOutSetVolume(IntPtr hwo, uint dwVolume);

    /// Master volume 0..100, or -1 if unavailable.
    public static int GetVolume()
    {
        try { return waveOutGetVolume(IntPtr.Zero, out uint v) == 0 ? (int)(v & 0xFFFF) * 100 / 65535 : -1; }
        catch { return -1; }
    }

    public static bool SetVolume(int pct)
    {
        try
        {
            uint l = (uint)(Math.Clamp(pct, 0, 100) * 65535 / 100);
            return waveOutSetVolume(IntPtr.Zero, (l << 16) | l) == 0;
        }
        catch { return false; }
    }

    [StructLayout(LayoutKind.Sequential)] private struct INPUT { public uint type; public KEYBDINPUT ki; }
    [StructLayout(LayoutKind.Sequential)]
    private struct KEYBDINPUT { public ushort wVk; public ushort wScan; public uint dwFlags; public uint time; public IntPtr extraInfo; }

    [DllImport("user32.dll")] private static extern uint SendInput(uint n, INPUT[] pInputs, int cbSize);
    private const uint INPUT_KEYBOARD = 1, KEYEVENTF_EXTENDEDKEY = 1, KEYEVENTF_KEYUP = 2;
    private const ushort VK_VOLUME_MUTE = 0xAD;

    /// Toggle system mute via the media key.
    public static void ToggleMute()
    {
        try
        {
            var arr = new[]
            {
                new INPUT { type = INPUT_KEYBOARD, ki = new KEYBDINPUT { wVk = VK_VOLUME_MUTE, dwFlags = KEYEVENTF_EXTENDEDKEY } },
                new INPUT { type = INPUT_KEYBOARD, ki = new KEYBDINPUT { wVk = VK_VOLUME_MUTE, dwFlags = KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP } },
            };
            SendInput((uint)arr.Length, arr, Marshal.SizeOf<INPUT>());
        }
        catch { /* best-effort */ }
    }
}

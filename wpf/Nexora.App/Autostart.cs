using System;
using System.Diagnostics;
using Microsoft.Win32;

namespace Nexora.App;

/// Windows autostart via the per-user Run key. No admin rights required.
public static class Autostart
{
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";
    private const string ValueName = "Nexora";

    private static string ExePath()
    {
        using var p = Process.GetCurrentProcess();
        return p.MainModule?.FileName ?? Environment.ProcessPath ?? "";
    }

    public static void Enable()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true)
                        ?? Registry.CurrentUser.CreateSubKey(RunKey);
        key.SetValue(ValueName, $"\"{ExePath()}\"");
    }

    public static void Disable()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        key?.DeleteValue(ValueName, throwOnMissingValue: false);
    }

    public static bool IsEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue(ValueName) != null;
    }

    /// Reconcile the registry with the persisted setting on startup.
    public static void ApplyFromSettings()
    {
        if (Settings.Bool("autostart", false)) Enable();
    }
}

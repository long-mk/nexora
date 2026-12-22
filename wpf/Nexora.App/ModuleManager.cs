using System;
using System.Collections.Generic;
using System.Text.Json;

namespace Nexora.App;

/// Central feature-module switch. Reads enabled state from the Rust core (`modules.list`),
/// and on toggle: persists (`modules.set`), starts/stops the backing background services
/// (so disabled features stop consuming CPU/RAM), and raises `Changed` so the pill sections
/// and dashboard navigation refresh. Disabled modules keep their stored data.
public static class ModuleManager
{
    private static readonly Dictionary<string, bool> _enabled = new();
    public static event Action? Changed;

    // module id → the pill section it controls (order defines the pill nav order after Clock).
    public static readonly (string id, string section)[] PillSections =
    {
        ("system", "System"),
        ("music", "Music"),
        ("clipboard", "Clipboard"),
        ("notifications", "Notifications"),
        ("productivity", "Productivity"),
        ("screen-tools", "Screen"),
        ("hardware-hud", "Hardware"),
        ("file-shelf", "Shelf"),
    };

    public static void Reload()
    {
        _enabled.Clear();
        try
        {
            using var doc = JsonDocument.Parse(CoreNative.Call("modules.list"));
            foreach (var m in doc.RootElement.EnumerateArray())
            {
                string id = m.GetProperty("id").GetString() ?? "";
                bool en = m.TryGetProperty("enabled", out var e) && e.ValueKind == JsonValueKind.True;
                if (!string.IsNullOrEmpty(id)) _enabled[id] = en;
            }
        }
        catch { /* core unavailable → treat all as enabled to avoid hiding everything */ }
    }

    /// Unknown ids default to enabled (fail-open) so infrastructure modules never vanish.
    public static bool IsEnabled(string id) => _enabled.TryGetValue(id, out var v) ? v : true;

    public static void SetEnabled(string id, bool on)
    {
        CoreNative.Call("modules.set", JsonSerializer.Serialize(new { id, enabled = on }));
        _enabled[id] = on;
        ApplyService(id, on);
        Changed?.Invoke();
    }

    private static void ApplyService(string id, bool on)
    {
        switch (id)
        {
            case "clipboard": if (on) ClipboardMonitor.Start(); else ClipboardMonitor.Stop(); break;
            case "music": if (on) MusicMonitor.Start(); else { MusicMonitor.Stop(); MusicPlayer.Stop(); } break;
            case "notifications": NotifyWatcher.SetEnabled(on && Settings.Bool("notif_capture", false)); break;
            case "productivity": if (on) { ProdScheduler.Start(); ReminderScheduler.Start(); } else { ProdScheduler.Stop(); ReminderScheduler.Stop(); } break;
            // system / hardware-hud / screen-tools / file-shelf are on-demand (no polling service to stop)
        }
    }

    /// Called once at startup: sync from core, then start only the services whose module is enabled.
    public static void StartEnabledServices()
    {
        Reload();
        if (IsEnabled("clipboard")) ClipboardMonitor.Start();
        if (IsEnabled("music")) MusicMonitor.Start();
        NotifyWatcher.SetEnabled(IsEnabled("notifications") && Settings.Bool("notif_capture", false));
        if (IsEnabled("productivity")) { ProdScheduler.Start(); ReminderScheduler.Start(); }
    }
}

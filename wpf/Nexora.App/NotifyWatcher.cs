using System;
using System.Collections.Generic;
using System.Text.Json;
using System.Windows.Automation;
using System.Windows.Threading;

namespace Nexora.App;

/// EXPERIMENTAL, off by default. Polls the desktop for Windows toast notification windows
/// (class "Windows.UI.Core.CoreWindow") via UI Automation and stores their text into the
/// notification center. Enable via Settings → "Bắt thông báo hệ thống". Needs real-world testing;
/// toast internals are not an OS contract and can change between Windows builds.
public static class NotifyWatcher
{
    private static DispatcherTimer? _timer;
    private static readonly HashSet<string> _seen = new();
    public static bool Enabled { get; private set; }

    public static void ApplyFromSettings() => SetEnabled(Settings.Bool("notif_capture", false));

    public static void SetEnabled(bool on)
    {
        if (on == Enabled) { if (on && _timer is null) Start(); return; }
        Enabled = on;
        if (on) Start();
        else Stop();
    }

    /// Stop UIA polling and release the timer (notifications module disabled).
    public static void Stop()
    {
        if (_timer is null) return;
        _timer.Stop();
        _timer = null;
        Enabled = false;
        _seen.Clear();
    }

    private static void Start()
    {
        _timer ??= new DispatcherTimer { Interval = TimeSpan.FromSeconds(2) };
        _timer.Tick += (_, _) => Poll();
        _timer.Start();
    }

    private static void Poll()
    {
        try
        {
            var root = AutomationElement.RootElement;
            var cond = new PropertyCondition(AutomationElement.ClassNameProperty, "Windows.UI.Core.CoreWindow");
            var wins = root.FindAll(TreeScope.Children, cond);
            foreach (AutomationElement w in wins)
            {
                string text = ExtractText(w);
                if (string.IsNullOrWhiteSpace(text) || text.Length < 2) continue;
                if (_seen.Add(text))
                    CoreNative.Call("notifications.add", JsonSerializer.Serialize(new { title = "Thông báo", body = text, source = "system" }));
            }
            if (_seen.Count > 300) _seen.Clear();
        }
        catch { /* UIA can throw when windows vanish mid-scan */ }
    }

    private static string ExtractText(AutomationElement w)
    {
        var texts = w.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.IsValuePatternAvailableProperty, false));
        var sb = new System.Text.StringBuilder();
        var all = w.FindAll(TreeScope.Descendants, Condition.TrueCondition);
        foreach (AutomationElement e in all)
        {
            try
            {
                if (e.Current.ControlType == ControlType.Text && !string.IsNullOrWhiteSpace(e.Current.Name))
                { sb.Append(e.Current.Name).Append(' '); if (sb.Length > 300) break; }
            }
            catch { }
        }
        return sb.ToString().Trim();
    }
}

using System;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;

namespace Nexora.App;

/// Polls the OS clipboard (STA UI thread) and persists new text entries into the Rust core.
/// The core dedupes identical consecutive content, so polling is cheap and safe.
public static class ClipboardMonitor
{
    private static DispatcherTimer? _timer;
    private static string _last = "";

    public static void Start()
    {
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        _timer.Tick += (_, _) => Poll();
        _timer.Start();
    }

    private static void Poll()
    {
        try
        {
            if (!Clipboard.ContainsText()) return;
            string s = Clipboard.GetText();
            if (string.IsNullOrWhiteSpace(s) || s == _last) return;
            _last = s;
            if (s.Length > 5000) s = s[..5000];
            CoreNative.Call("clipboard.add", JsonSerializer.Serialize(new { content = s, kind = "text" }));
        }
        catch
        {
            // Clipboard can be transiently locked by another process; skip this tick.
        }
    }
}

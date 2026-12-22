using System;
using System.Text.Json;
using System.Windows.Threading;

namespace Nexora.App;

/// Periodically checks the core for reminders that have come due and not yet notified,
/// raises a tray balloon for each, and marks it notified (so it fires once).
public static class ReminderScheduler
{
    private static DispatcherTimer? _timer;

    public static void Start()
    {
        if (_timer is not null) return;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
        Tick();
    }

    /// Stop the 20s due-check (productivity module disabled).
    public static void Stop()
    {
        if (_timer is null) return;
        _timer.Stop();
        _timer = null;
    }

    private static void Tick()
    {
        try
        {
            using var doc = JsonDocument.Parse(CoreNative.Call("reminders.due"));
            foreach (var r in doc.RootElement.EnumerateArray())
            {
                long id = r.GetProperty("id").GetInt64();
                string body = r.GetProperty("body").GetString() ?? "Nhắc nhở";
                App.ShowBalloon("NEXORA nhắc", body);
                CoreNative.Call("reminders.markNotified", $"{{\"id\":{id}}}");
            }
        }
        catch { /* scheduler is best-effort */ }
    }
}

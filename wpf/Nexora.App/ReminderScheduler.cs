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
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(20) };
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
        Tick();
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

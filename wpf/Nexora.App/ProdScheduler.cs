using System;
using System.Windows.Threading;

namespace Nexora.App;

/// In-app countdown timer + pomodoro cycles. Runs on a 1s DispatcherTimer; fires a tray balloon
/// when a timer completes or a pomodoro phase switches. Pure C# state (no DB needed).
public static class ProdScheduler
{
    public static event Action? Changed;

    // Countdown timer
    public static int TimerTotalSec { get; private set; }
    public static int TimerRemainingSec { get; private set; }
    public static bool TimerRunning { get; private set; }

    // Pomodoro
    public static bool PomoRunning { get; private set; }
    public static bool PomoOnBreak { get; private set; }
    public static int PomoRemainingSec { get; private set; }
    public static int PomoCycles { get; private set; }
    public static int WorkMin => Math.Max(1, int.TryParse(Settings.Str("pomo_work", "25"), out var w) ? w : 25);
    public static int BreakMin => Math.Max(1, int.TryParse(Settings.Str("pomo_break", "5"), out var b) ? b : 5);

    private static DispatcherTimer? _timer;

    public static void Start()
    {
        if (_timer is not null) return;
        if (PomoRemainingSec == 0) PomoRemainingSec = WorkMin * 60;
        _timer = new DispatcherTimer { Interval = TimeSpan.FromSeconds(1) };
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
    }

    /// Stop the 1s tick (productivity module disabled). State is preserved and resumes on Start().
    public static void Stop()
    {
        if (_timer is null) return;
        _timer.Stop();
        _timer = null;
    }

    private static void Tick()
    {
        bool dirty = false;
        if (TimerRunning && TimerRemainingSec > 0)
        {
            TimerRemainingSec--; dirty = true;
            if (TimerRemainingSec == 0) { TimerRunning = false; App.ShowBalloon("Hẹn giờ", "Hết giờ!"); }
        }
        if (PomoRunning && PomoRemainingSec > 0)
        {
            PomoRemainingSec--; dirty = true;
            if (PomoRemainingSec == 0)
            {
                if (!PomoOnBreak) { PomoOnBreak = true; PomoRemainingSec = BreakMin * 60; App.ShowBalloon("Pomodoro", "Xong hiệp — nghỉ tay!"); }
                else { PomoOnBreak = false; PomoCycles++; PomoRemainingSec = WorkMin * 60; App.ShowBalloon("Pomodoro", "Hết nghỉ — quay lại làm!"); }
            }
        }
        if (dirty) Changed?.Invoke();
    }

    public static void TimerStart(int seconds) { TimerTotalSec = seconds; TimerRemainingSec = seconds; TimerRunning = true; Changed?.Invoke(); }
    public static void TimerPause() { TimerRunning = false; Changed?.Invoke(); }
    public static void TimerResume() { if (TimerRemainingSec > 0) TimerRunning = true; Changed?.Invoke(); }
    public static void TimerStop() { TimerRunning = false; TimerRemainingSec = 0; TimerTotalSec = 0; Changed?.Invoke(); }

    public static void PomoStart() { if (!PomoRunning) { if (PomoRemainingSec == 0) { PomoOnBreak = false; PomoRemainingSec = WorkMin * 60; } PomoRunning = true; Changed?.Invoke(); } }
    public static void PomoPause() { PomoRunning = false; Changed?.Invoke(); }
    public static void PomoReset() { PomoRunning = false; PomoOnBreak = false; PomoRemainingSec = WorkMin * 60; Changed?.Invoke(); }
    public static void PomoSet(int work, int brk) { Settings.Set("pomo_work", Math.Max(1, work).ToString()); Settings.Set("pomo_break", Math.Max(1, brk).ToString()); if (!PomoRunning) PomoRemainingSec = WorkMin * 60; Changed?.Invoke(); }

    public static string Fmt(int s) => $"{s / 60:00}:{s % 60:00}";
}

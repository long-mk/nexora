using System;
using System.IO;
using System.Threading;
using System.Windows;
using WinForms = System.Windows.Forms;
using Drawing = System.Drawing;

namespace Nexora.App;

public partial class App : Application
{
    public static string DbPath { get; private set; } = "";
    public static IslandWindow? Island { get; private set; }
    public static App? Self { get; private set; }

    private Mutex? _mutex;
    private WinForms.NotifyIcon? _tray;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        Self = this;

        // Single instance: a second launch exits quietly (keeps one pill on screen).
        _mutex = new Mutex(initiallyOwned: true, @"Local\NexoraWpf.SingleInstance", out bool isNew);
        if (!isNew)
        {
            Shutdown();
            return;
        }

        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NexoraWpf");
        Directory.CreateDirectory(dir);
        DbPath = Path.Combine(dir, "nexora.db");

        // Runtime error capture: record anything that would otherwise crash silently or be swallowed, so
        // real-use failures are readable afterwards. Non-fatal → log and keep running where possible.
        AppDomain.CurrentDomain.UnhandledException += (_, a) => AppLog.Error("AppDomain", a.ExceptionObject as Exception);
        DispatcherUnhandledException += (_, a) => { AppLog.Error("Dispatcher", a.Exception); a.Handled = true; };
        System.Threading.Tasks.TaskScheduler.UnobservedTaskException += (_, a) => { AppLog.Error("Task", a.Exception); a.SetObserved(); };
        AppLog.Log($"--- startup v (pid {System.Diagnostics.Process.GetCurrentProcess().Id}) ---");

        CoreNative.Init(DbPath);

        PreferIntegratedGpu(); // portable perf: on Optimus/hybrid laptops, prefer the GPU driving the display so WPF presents at native refresh (not capped by dGPU→panel copy). Applies from the next launch.
        Theme.Apply();
        Autostart.ApplyFromSettings();
        // Start only the background services whose feature-module is enabled (disabled ones idle → less RAM/CPU).
        ModuleManager.StartEnabledServices();
        // Load the saved YouTube Music session up front so the pill reflects "logged in" immediately
        // (previously it was only loaded when the Dashboard opened → pill wrongly showed the login button).
        YtmClient.Session ??= YtmSession.Load();
        // Restore the persisted InnerTube visitorData so the FIRST player request after a cold start is
        // already attested (fixes "silent / LOGIN_REQUIRED right after reopening" without touching home).
        YtmClient.RestoreVisitor(Settings.Str("ytm_visitor"));
        // Restore + refresh the live WEB_REMIX client version so home/search sit in the same personalization
        // bucket as the web (a stale pinned version yields a different, sparser feed). Fire-and-forget.
        YtmClient.RestoreClientVersion(Settings.Str("ytm_clientver"));
        _ = System.Threading.Tasks.Task.Run(async () => { try { await YtmClient.RefreshClientVersionAsync(); } catch { } });
        _ = System.Threading.Tasks.Task.Run(FfmpegNative.CleanupStaleTempFiles);

        Island = new IslandWindow();
        Island.Show();
        SetupTray();

        if (!Settings.Bool("first_run_done", false))
        {
            var w = new WelcomeWindow();
            w.Closed += (_, _) => Settings.Set("first_run_done", true);
            w.Show();
        }

        if (Environment.GetEnvironmentVariable("NEXORA_CAPTURE") == "1")
            ScreenToolsService.CaptureToFolder();
    }

    private void SetupTray()
    {
        Drawing.Icon icon;
        try { icon = new Drawing.Icon(Path.Combine(AppContext.BaseDirectory, "app.ico")); }
        catch { icon = Drawing.SystemIcons.Application; }
        _tray = new WinForms.NotifyIcon
        {
            Icon = icon,
            Visible = true,
            Text = "NEXORA",
        };
        var menu = new WinForms.ContextMenuStrip();
        menu.Items.Add("Mở Dashboard", null, (_, _) => OpenDashboard());
        menu.Items.Add(new WinForms.ToolStripSeparator());
        menu.Items.Add("Thoát", null, (_, _) => { _tray!.Visible = false; Shutdown(); });
        _tray.ContextMenuStrip = menu;
        _tray.DoubleClick += (_, _) => OpenDashboard();
    }

    public static void OpenDashboard() => Island?.ShowDashboard();

    /// Self-register the Windows per-app GPU preference (Power saving = the iGPU that drives the laptop panel)
    /// for this executable path, so hybrid/Optimus machines present WPF at native refresh instead of ~60Hz.
    /// Only writes when the user hasn't set an explicit preference. Reversible: delete the value.
    private static void PreferIntegratedGpu()
    {
        try
        {
            string path = Environment.ProcessPath ?? "";
            if (string.IsNullOrEmpty(path)) return;
            using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\DirectX\UserGpuPreferences");
            if (key?.GetValue(path) is null) key?.SetValue(path, "GpuPreference=1;");
        }
        catch { /* best-effort; never block startup */ }
    }

    public static void ShowBalloon(string title, string body)
    {
        try { Self?._tray?.ShowBalloonTip(4000, title, body, WinForms.ToolTipIcon.Info); }
        catch { /* balloon is best-effort */ }
    }

    protected override void OnExit(ExitEventArgs e)
    {
        if (_tray is not null) { _tray.Visible = false; _tray.Dispose(); }
        _mutex?.Dispose();
        base.OnExit(e);
    }
}

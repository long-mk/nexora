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
        CoreNative.Init(DbPath);

        Theme.Apply();
        Autostart.ApplyFromSettings();
        ClipboardMonitor.Start();
        MusicMonitor.Start();
        ProdScheduler.Start();
        NotifyWatcher.ApplyFromSettings();

        Island = new IslandWindow();
        Island.Show();
        SetupTray();
        ReminderScheduler.Start();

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

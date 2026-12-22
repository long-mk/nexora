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

    private Mutex? _mutex;
    private WinForms.NotifyIcon? _tray;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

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

        Island = new IslandWindow();
        Island.Show();
        SetupTray();

        if (Environment.GetEnvironmentVariable("NEXORA_CAPTURE") == "1")
            ScreenCapture.CapturePrimary();
    }

    private void SetupTray()
    {
        _tray = new WinForms.NotifyIcon
        {
            Icon = Drawing.SystemIcons.Application,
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

    protected override void OnExit(ExitEventArgs e)
    {
        if (_tray is not null) { _tray.Visible = false; _tray.Dispose(); }
        _mutex?.Dispose();
        base.OnExit(e);
    }
}

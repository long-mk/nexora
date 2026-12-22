using System;
using System.IO;
using System.Windows;

namespace Nexora.App;

public partial class App : Application
{
    public static string DbPath { get; private set; } = "";

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        string dir = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NexoraWpf");
        Directory.CreateDirectory(dir);
        DbPath = Path.Combine(dir, "nexora.db");
        CoreNative.Init(DbPath);
        ClipboardMonitor.Start();
    }
}

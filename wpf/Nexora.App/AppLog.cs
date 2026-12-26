using System;
using System.IO;
using System.Text;

namespace Nexora.App;

/// Lightweight runtime error log so silent failures / crashes are recorded to disk and can be read back
/// after real use (this environment can't reliably drive the UI, so the app self-reports). Writes timestamped
/// lines to %LOCALAPPDATA%\NexoraWpf\app_error.log, thread-safe, size-capped (truncates when too large).
public static class AppLog
{
    private static readonly object Gate = new();
    private static string Path => System.IO.Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NexoraWpf", "app_error.log");
    private const long MaxBytes = 512 * 1024; // keep the log small; rotate by trimming the head

    public static void Log(string msg) => Write(msg);

    public static void Error(string where, Exception? ex)
    {
        try { Write($"ERROR {where}: {ex?.GetType().Name}: {ex?.Message}\n{ex?.StackTrace}"); }
        catch { /* logging must never throw */ }
    }

    private static void Write(string msg)
    {
        try
        {
            lock (Gate)
            {
                var p = Path;
                try { if (new FileInfo(p).Length > MaxBytes) { var all = File.ReadAllText(p); File.WriteAllText(p, all.Substring(all.Length / 2)); } }
                catch { }
                File.AppendAllText(p, $"{DateTime.Now:yyyy-MM-dd HH:mm:ss.fff} {msg}{Environment.NewLine}", Encoding.UTF8);
            }
        }
        catch { /* never let logging crash the app */ }
    }
}

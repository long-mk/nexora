using System;
using System.IO;
using System.Security.Cryptography;
using System.Text.Json;
using System.Windows;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Nexora.App;

/// Polls the OS clipboard (STA UI thread) and persists new text OR image entries into the Rust core.
/// Images are saved as PNG files under app data; the core stores kind="image" + the file path.
public static class ClipboardMonitor
{
    private static DispatcherTimer? _timer;
    private static string _lastText = "";
    private static string _lastImgHash = "";
    private static uint _lastSeq;

    [System.Runtime.InteropServices.DllImport("user32.dll")]
    private static extern uint GetClipboardSequenceNumber();

    public static string ImageDir => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NexoraWpf", "clipboard");

    public static void Start()
    {
        if (_timer is not null) return; // already running
        Directory.CreateDirectory(ImageDir);
        _timer = new DispatcherTimer { Interval = TimeSpan.FromMilliseconds(900) };
        _timer.Tick += (_, _) => Poll();
        _timer.Start();
    }

    /// Stop polling and release the timer to free resources (called when the clipboard module is disabled).
    public static void Stop()
    {
        if (_timer is null) return;
        _timer.Stop();
        _timer = null;
    }

    private static void Poll()
    {
        try
        {
            uint seq = GetClipboardSequenceNumber();
            if (seq == _lastSeq) return;
            _lastSeq = seq;

            if (Clipboard.ContainsImage())
            {
                var src = Clipboard.GetImage();
                if (src is null) return;
                var enc = new PngBitmapEncoder();
                enc.Frames.Add(BitmapFrame.Create(src));
                using var ms = new MemoryStream();
                enc.Save(ms);
                byte[] bytes = ms.ToArray();
                string hash = Convert.ToHexString(SHA1.HashData(bytes));
                if (hash == _lastImgHash) return;
                _lastImgHash = hash;
                _lastText = "";
                string file = Path.Combine(ImageDir, $"clip_{DateTime.Now:yyyyMMdd_HHmmss_fff}_{hash[..6]}.png");
                File.WriteAllBytes(file, bytes);
                CoreNative.Call("clipboard.add", JsonSerializer.Serialize(new { content = file, kind = "image" }));
                return;
            }

            if (Clipboard.ContainsText())
            {
                string s = Clipboard.GetText();
                if (string.IsNullOrWhiteSpace(s) || s == _lastText) return;
                _lastText = s;
                _lastImgHash = "";
                if (s.Length > 5000) s = s[..5000];
                CoreNative.Call("clipboard.add", JsonSerializer.Serialize(new { content = s, kind = "text" }));
            }
        }
        catch { /* clipboard transiently locked; skip */ }
    }
}

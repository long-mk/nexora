using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Media.Imaging;

namespace Nexora.App;

public sealed record ShotInfo(string Path, string Name, long ModifiedMs, int Width, int Height);

/// Screen Tools (mirror mode): reads the OS Screenshots folder directly (FOLDERID_Screenshots, so
/// it is correct per-machine including OneDrive redirection). One copy per file, delete -> Recycle
/// Bin. Mirrors the Tauri core/screentools.rs behaviour in the WPF port.
public static class ScreenToolsService
{
    private static readonly string[] ImageExt = { ".png", ".jpg", ".jpeg", ".bmp", ".gif", ".webp" };

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHGetKnownFolderPath(ref Guid rfid, int flags, IntPtr token, out IntPtr pPath);

    [DllImport("ole32.dll")]
    private static extern void CoTaskMemFree(IntPtr pv);

    private static Guid FOLDERID_Screenshots = new("B7BEDE81-DF94-4682-A7D8-57A52620B86F");

    /// The user's Screenshots folder (relocated-aware); falls back to %USERPROFILE%\Pictures\Screenshots.
    public static string ScreenshotsDir()
    {
        try
        {
            if (SHGetKnownFolderPath(ref FOLDERID_Screenshots, 0, IntPtr.Zero, out IntPtr p) == 0 && p != IntPtr.Zero)
            {
                string s = Marshal.PtrToStringUni(p) ?? "";
                CoTaskMemFree(p);
                if (!string.IsNullOrEmpty(s) && Path.IsPathRooted(s)) return s;
            }
        }
        catch { /* fall through */ }
        return Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures), "Screenshots");
    }

    private static bool IsImage(string path) => Array.IndexOf(ImageExt, Path.GetExtension(path).ToLowerInvariant()) >= 0;

    /// List images newest-first, capped at limit. Does NOT decode each file (fast even with many shots);
    /// dimensions are intentionally not read since no consumer uses them.
    public static List<ShotInfo> List(int limit = 300)
    {
        var dir = ScreenshotsDir();
        var outList = new List<ShotInfo>();
        if (!Directory.Exists(dir)) return outList;
        try
        {
            foreach (var path in Directory.EnumerateFiles(dir))
            {
                if (!IsImage(path)) continue;
                long mt;
                try { mt = new DateTimeOffset(File.GetLastWriteTimeUtc(path)).ToUnixTimeMilliseconds(); }
                catch { continue; }
                outList.Add(new ShotInfo(path, Path.GetFileName(path), mt, 0, 0));
            }
        }
        catch { /* unreadable folder */ }
        outList.Sort((a, b) => b.ModifiedMs.CompareTo(a.ModifiedMs));
        if (outList.Count > limit) outList.RemoveRange(limit, outList.Count - limit);
        return outList;
    }

    // Decoded-thumbnail cache keyed by "path|width" so re-renders (section switch, expand) don't re-decode.
    // Thumb() may be called from background threads (async pill load) → guard with a lock.
    private static readonly Dictionary<string, BitmapImage> _thumbCache = new();
    private static readonly object _thumbLock = new();
    private const int ThumbCacheCap = 48;

    /// Release decoded thumbnails (called on memory trim, e.g. after the Dashboard closes).
    public static void ClearThumbCache()
    {
        lock (_thumbLock) { _thumbCache.Clear(); }
    }

    public static BitmapImage Thumb(string path, int decodeWidth = 220)
    {
        string key = path + "|" + decodeWidth;
        lock (_thumbLock)
        {
            if (_thumbCache.TryGetValue(key, out var hit)) return hit;
        }
        try
        {
            var bi = new BitmapImage();
            bi.BeginInit();
            bi.CacheOption = BitmapCacheOption.OnLoad;
            bi.CreateOptions = BitmapCreateOptions.IgnoreImageCache;
            bi.DecodePixelWidth = decodeWidth;
            bi.UriSource = new Uri(path);
            bi.EndInit();
            bi.Freeze();
            lock (_thumbLock)
            {
                if (_thumbCache.Count >= ThumbCacheCap) _thumbCache.Clear();
                _thumbCache[key] = bi;
            }
            return bi;
        }
        catch { return null!; }
    }

    // --- Recycle Bin (SHFileOperationW with FOF_ALLOWUNDO) ---
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEOPSTRUCTW
    {
        public IntPtr hwnd;
        public uint wFunc;
        public string pFrom;
        public string pTo;
        public ushort fFlags;
        public bool fAnyOperationsAborted;
        public IntPtr hNameMappings;
        public string lpszProgressTitle;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHFileOperationW(ref SHFILEOPSTRUCTW lpFileOp);

    private const uint FO_DELETE = 3;
    private const ushort FOF_SILENT = 0x0004, FOF_ALLOWUNDO = 0x0040, FOF_NOCONFIRMATION = 0x0100, FOF_NOERRORUI = 0x0400;

    /// Move a file to the Windows Recycle Bin (recoverable). True on success (incl. already gone).
    public static bool Recycle(string path)
    {
        try
        {
            var op = new SHFILEOPSTRUCTW
            {
                hwnd = IntPtr.Zero,
                wFunc = FO_DELETE,
                pFrom = path + "\0\0", // double-NUL terminated
                pTo = "\0\0",
                fFlags = (ushort)(FOF_SILENT | FOF_ALLOWUNDO | FOF_NOCONFIRMATION | FOF_NOERRORUI),
                lpszProgressTitle = "",
            };
            int code = SHFileOperationW(ref op);
            return code == 0 || code == 124; // 124 = file not found (already gone)
        }
        catch { return false; }
    }

    /// Move Screenshots-folder images older than `days` to the Recycle Bin. 0 = off. Returns count.
    public static int Prune(int days)
    {
        if (days <= 0) return 0;
        long cutoff = DateTimeOffset.UtcNow.AddDays(-days).ToUnixTimeMilliseconds();
        int n = 0;
        foreach (var s in List(100000))
            if (s.ModifiedMs < cutoff && Recycle(s.Path)) n++;
        return n;
    }

    /// Capture the primary screen straight into the Screenshots folder (so it appears in the mirror).
    public static string? CaptureToFolder()
    {
        try
        {
            string dir = ScreenshotsDir();
            Directory.CreateDirectory(dir);
            var b = System.Windows.Forms.Screen.PrimaryScreen?.Bounds ?? new System.Drawing.Rectangle(0, 0, 1920, 1080);
            using var bmp = new System.Drawing.Bitmap(b.Width, b.Height, System.Drawing.Imaging.PixelFormat.Format32bppArgb);
            using (var g = System.Drawing.Graphics.FromImage(bmp))
                g.CopyFromScreen(b.X, b.Y, 0, 0, b.Size);
            string file = Path.Combine(dir, $"NEXORA_{DateTime.Now:yyyyMMdd_HHmmss}.png");
            bmp.Save(file, System.Drawing.Imaging.ImageFormat.Png);
            return file;
        }
        catch { return null; }
    }
}

using System;
using System.Collections.Concurrent;
using System.IO;
using System.Threading;
using System.Windows.Media.Imaging;
using Microsoft.WindowsAPICodePack.Shell;

namespace Nexora.App;

/// Audio metadata read through the Windows Shell property system (same data Explorer shows):
/// title / artist / album / year / track + embedded album art. No bundled GPL, OS-backed codecs.
/// Shell COM is apartment-threaded, so reads run on a short-lived STA thread and the bitmap is
/// frozen before it crosses back to the UI thread. Results are cached per path + write-time.
public sealed record TrackMeta(string Title, string Artist, string Album, int Year, int Track, BitmapSource? Art)
{
    public static readonly TrackMeta Empty = new("", "", "", 0, 0, null);
}

public static class MusicMeta
{
    private static readonly ConcurrentDictionary<string, TrackMeta> _cache = new();

    // Real covers are typically >= 200px; the OS generic music icon is small. Accept art only
    // when it is large enough to be an actual embedded picture, so we never fake a cover.
    private const int MinArtSide = 96;

    public static TrackMeta Read(string path)
    {
        if (string.IsNullOrEmpty(path)) return TrackMeta.Empty;
        long stamp;
        try { stamp = File.GetLastWriteTimeUtc(path).Ticks; } catch { stamp = 0; }
        var key = path + "|" + stamp;
        if (_cache.TryGetValue(key, out var hit)) return hit;

        var meta = ReadOnSta(path);
        _cache[key] = meta;
        return meta;
    }

    private static TrackMeta ReadOnSta(string path)
    {
        TrackMeta result = TrackMeta.Empty;
        var t = new Thread(() => result = ReadCore(path));
        t.SetApartmentState(ApartmentState.STA);
        t.IsBackground = true;
        t.Start();
        t.Join();
        return result;
    }

    private static TrackMeta ReadCore(string path)
    {
        try
        {
            using var sf = ShellFile.FromFilePath(path);
            var p = sf.Properties;

            string title  = Str(() => p.System.Title.Value);
            string artist = Any(() => p.System.Music.Artist.Value);
            string album  = Str(() => p.System.Music.AlbumTitle.Value);
            int year      = Num(() => Convert.ToInt32(p.System.Media.Year.Value));
            int track     = Num(() => Convert.ToInt32(p.System.Music.TrackNumber.Value));

            BitmapSource? art = null;
            try
            {
                var bmp = sf.Thumbnail.BitmapSource;
                if (bmp is not null && bmp.PixelWidth >= MinArtSide && bmp.PixelHeight >= MinArtSide)
                {
                    bmp.Freeze();
                    art = bmp;
                }
            }
            catch { /* no thumbnail provider */ }

            if (string.IsNullOrEmpty(title)) title = Path.GetFileNameWithoutExtension(path);
            return new TrackMeta(title, artist, album, year, track, art);
        }
        catch { return new TrackMeta(Path.GetFileNameWithoutExtension(path), "", "", 0, 0, null); }
    }

    private static string Str(Func<string?> f) { try { return f() ?? ""; } catch { return ""; } }
    private static string Any(Func<object?> f)
    {
        try { return f() switch { string[] a => string.Join(", ", a), var v => v?.ToString() ?? "" }; }
        catch { return ""; }
    }
    private static int Num(Func<int> f) { try { return f(); } catch { return 0; } }
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace Nexora.App;

/// Local music player built on WPF's MediaPlayer (no native deps). Scans a folder, plays with
/// queue/seek/volume/repeat, records history + favorites in the Rust core. Artwork/tags deferred.
public static class MusicPlayer
{
    private static readonly MediaPlayer _player = new();
    private static readonly DispatcherTimer _posTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    public static event Action? Changed;

    public static List<string> Playlist { get; private set; } = new();
    public static int Index { get; private set; } = -1;
    public static bool IsPlaying { get; private set; }
    public static bool Repeat { get; set; }
    public static bool Shuffle { get; set; }
    private static readonly Random _rng = new();
    public static string? CurrentPath => (Index >= 0 && Index < Playlist.Count) ? Playlist[Index] : null;
    public static string CurrentName => CurrentPath is null ? "" : Path.GetFileNameWithoutExtension(CurrentPath!);
    public static TimeSpan Position => _player.Position;
    public static TimeSpan Duration => _player.NaturalDuration.HasTimeSpan ? _player.NaturalDuration.TimeSpan : TimeSpan.Zero;

    // Album art + tags (read async on track change; falls back to the filename until loaded).
    public static TrackMeta Meta { get; private set; } = TrackMeta.Empty;
    public static string Title => Meta.Title;
    public static string Artist => Meta.Artist;
    public static string Album => Meta.Album;
    public static BitmapSource? Art => Meta.Art;
    private static string? _metaFor; // path the current Meta belongs to

    // YouTube Music source (search results as a queue; streams resolve lazily per pick).
    public static List<YtmSong> YtResults { get; private set; } = new();
    public static int YtIndex { get; private set; } = -1;
    public static bool UsingYouTube { get; private set; }
    public static YtmSong? YtCurrent => (YtIndex >= 0 && YtIndex < YtResults.Count) ? YtResults[YtIndex] : null;

    private static readonly string[] Ext = { ".mp3", ".wav", ".m4a", ".flac", ".wma", ".aac", ".ogg" };

    public static string DefaultDir =>
        Settings.Str("music_dir", "") is { Length: > 0 } d ? d : Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);

    static MusicPlayer()
    {
        _player.MediaOpened += (_, _) => Changed?.Invoke();
        _player.MediaEnded += (_, _) => { if (Repeat) PlayIndex(Index); else Next(); };
        _player.MediaFailed += (_, _) => { IsPlaying = false; Changed?.Invoke(); };
        _posTimer.Tick += (_, _) => Changed?.Invoke();
    }

    public static int Scan(string dir)
    {
        var list = new List<string>();
        try
        {
            if (Directory.Exists(dir))
                foreach (var f in Directory.EnumerateFiles(dir, "*.*", SearchOption.AllDirectories))
                    if (Array.IndexOf(Ext, Path.GetExtension(f).ToLowerInvariant()) >= 0)
                        list.Add(f);
        }
        catch { /* unreadable dir */ }
        Playlist = list;
        Changed?.Invoke();
        return list.Count;
    }

    public static void PlayIndex(int i)
    {
        if (i < 0 || i >= Playlist.Count) return;
        Index = i;
        try
        {
            _player.Open(new Uri(Playlist[i]));
            _player.Play();
            IsPlaying = true;
            _posTimer.Start();
            CoreNative.Call("music.history.add", JsonSerializer.Serialize(new { path = Playlist[i] }));
            CoreNative.Call("app_flags.set", JsonSerializer.Serialize(new { key = "music_resume", value = Playlist[i] }));
        }
        catch { IsPlaying = false; }
        Changed?.Invoke();
        LoadMeta(Playlist[i]);
    }

    /// Read tags + album art off the UI thread; publish only if still on the same track.
    private static async void LoadMeta(string path)
    {
        Meta = new TrackMeta(Path.GetFileNameWithoutExtension(path), "", "", 0, 0, null);
        _metaFor = path;
        try
        {
            var m = await Task.Run(() => MusicMeta.Read(path));
            if (_metaFor != path) return;
            Meta = m;
            Changed?.Invoke();
        }
        catch { /* metadata is best-effort; keep filename fallback */ }
    }

    public static void Toggle()
    {
        if (UsingYouTube)
        {
            if (YtIndex < 0) { if (YtResults.Count > 0) PlayYt(0); return; }
            if (IsPlaying) { _player.Pause(); IsPlaying = false; }
            else { _player.Play(); IsPlaying = true; _posTimer.Start(); }
            Changed?.Invoke();
            return;
        }
        if (Index < 0) { if (Playlist.Count > 0) PlayIndex(0); return; }
        if (IsPlaying) { _player.Pause(); IsPlaying = false; }
        else { _player.Play(); IsPlaying = true; _posTimer.Start(); }
        Changed?.Invoke();
    }

    public static void Stop() { _player.Stop(); IsPlaying = false; _posTimer.Stop(); Changed?.Invoke(); }
    public static void Next()
    {
        if (UsingYouTube)
        {
            if (YtResults.Count == 0) return;
            if (Shuffle && YtResults.Count > 1) { int n; do { n = _rng.Next(YtResults.Count); } while (n == YtIndex); PlayYt(n); }
            else PlayYt((YtIndex + 1 + YtResults.Count) % YtResults.Count);
            return;
        }
        if (Playlist.Count == 0) return;
        if (Shuffle && Playlist.Count > 1)
        {
            int n; do { n = _rng.Next(Playlist.Count); } while (n == Index);
            PlayIndex(n);
        }
        else PlayIndex((Index + 1 + Playlist.Count) % Playlist.Count);
    }
    public static void Prev()
    {
        if (UsingYouTube) { if (YtResults.Count > 0) PlayYt((YtIndex - 1 + YtResults.Count) % YtResults.Count); return; }
        if (Playlist.Count > 0) PlayIndex((Index - 1 + Playlist.Count) % Playlist.Count);
    }

    /// Play a YouTube Music search result: resolve its plain stream URL + artwork, then stream it.
    public static async void PlayYt(int i)
    {
        if (i < 0 || i >= YtResults.Count) return;
        UsingYouTube = true;
        YtIndex = i;
        var song = YtResults[i];
        Meta = new TrackMeta(song.Title, song.Artist, song.Album, 0, 0, null);
        _metaFor = "yt:" + song.VideoId;
        Changed?.Invoke();
        try
        {
            var url = await YtmClient.GetAudioUrlAsync(song.VideoId);
            var art = await YtmClient.GetArtAsync(song.ThumbUrl);
            if (YtIndex != i || _metaFor != "yt:" + song.VideoId) return; // superseded by a newer pick
            Meta = new TrackMeta(song.Title, song.Artist, song.Album, 0, 0, art);
            if (string.IsNullOrEmpty(url)) { IsPlaying = false; Changed?.Invoke(); return; }
            _player.Open(new Uri(url));
            _player.Play();
            IsPlaying = true;
            _posTimer.Start();
        }
        catch { IsPlaying = false; }
        Changed?.Invoke();
    }

    /// Replace the YouTube queue with fresh search results and start from the top.
    public static void SetYouTubeResults(List<YtmSong> results) { YtResults = results; YtIndex = -1; UsingYouTube = results.Count > 0; }

    /// Restore the last-played index (from app_flags) after a folder scan, without auto-playing.
    public static void RestoreResume()
    {
        try
        {
            using var doc = System.Text.Json.JsonDocument.Parse(CoreNative.Call("app_flags.get"));
            if (doc.RootElement.TryGetProperty("music_resume", out var v) && v.ValueKind == System.Text.Json.JsonValueKind.String)
            {
                int i = Playlist.IndexOf(v.GetString()!);
                if (i >= 0) Index = i;
            }
        }
        catch { }
    }
    public static void Seek(double seconds) { try { _player.Position = TimeSpan.FromSeconds(Math.Max(0, seconds)); Changed?.Invoke(); } catch { } }
    public static void SetVolume(double v01) => _player.Volume = Math.Clamp(v01, 0, 1);
    public static double Volume => _player.Volume;
}

using System;
using System.Collections.Generic;
using System.IO;
using System.Net.Http;
using System.Text.Json;
using System.Threading.Tasks;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using NAudio.Wave;
using NAudio.Wave.SampleProviders;

namespace Nexora.App;

/// Music playback on NAudio (WASAPI). Handles local files (AudioFileReader) and YouTube Music
/// streams (MediaFoundationReader over the plain VISIONOS URL). Queue/seek/volume/repeat/shuffle;
/// history + favorites recorded in the Rust core. Reader + output are built off the UI thread.
public static class MusicPlayer
{
    private static readonly DispatcherTimer _posTimer = new() { Interval = TimeSpan.FromMilliseconds(500) };
    public static event Action? Changed;

    private static WasapiOut? _out;
    private static WaveStream? _reader;
    private static VolumeSampleProvider? _volume;
    private static double _vol = 1.0; // app plays at full; Windows system volume controls it (no in-app slider)
    private static volatile bool _manualStop;   // true while stopping/seeking/switching (suppress end-advance)
    private static int _gen;                    // playback generation, to drop superseded opens

    public static List<string> Playlist { get; private set; } = new();
    public static int Index { get; private set; } = -1;
    public static bool IsPlaying { get; private set; }
    public static bool Repeat { get; set; }
    public static bool Shuffle { get; set; }
    private static readonly Random _rng = new();
    public static string? CurrentPath => (Index >= 0 && Index < Playlist.Count) ? Playlist[Index] : null;
    public static string CurrentName => CurrentPath is null ? "" : Path.GetFileNameWithoutExtension(CurrentPath!);

    public static TimeSpan Position => _reader is { } r && r.WaveFormat.AverageBytesPerSecond > 0
        ? TimeSpan.FromSeconds(r.Position / (double)r.WaveFormat.AverageBytesPerSecond) : TimeSpan.Zero;
    public static TimeSpan Duration => _reader is { } r && r.Length > 0 && r.WaveFormat.AverageBytesPerSecond > 0
        ? TimeSpan.FromSeconds(r.Length / (double)r.WaveFormat.AverageBytesPerSecond) : TimeSpan.Zero;

    // Album art + tags (read async on track change; falls back to the filename until loaded).
    public static TrackMeta Meta { get; private set; } = TrackMeta.Empty;
    public static string Title => Meta.Title;
    public static string Artist => Meta.Artist;
    public static string Album => Meta.Album;
    public static BitmapSource? Art => Meta.Art;
    private static string? _metaFor;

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
        _posTimer.Tick += (_, _) => Raise();
    }

    /// Raise Changed on the UI thread (subscribers touch WPF visuals).
    private static void Raise()
    {
        var d = System.Windows.Application.Current?.Dispatcher;
        if (d is null || d.CheckAccess()) Changed?.Invoke();
        else d.BeginInvoke(() => Changed?.Invoke());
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
        Raise();
        return list.Count;
    }

    private static void DisposePlayback()
    {
        _manualStop = true;
        var o = _out; var r = _reader; var eq = _eq;
        _out = null; _reader = null; _volume = null; _eq = null;
        try { if (o is not null) { o.PlaybackStopped -= OnStopped; o.Stop(); o.Dispose(); } } catch { }
        try { r?.Dispose(); } catch { }
        try { eq?.Dispose(); } catch { }
    }

    /// Open + play a source (http URL or local file) off the UI thread; ignore if superseded.
    private static void PlaySource(string source, int gen)
    {
        DisposePlayback();
        IsPlaying = false;
        Raise();
        Task.Run(() =>
        {
            // Aeri-style: stream the plain VISIONOS URL directly through MediaFoundationReader (googlevideo
            // serves every byte range for it, no PO token, no local file). Local files use AudioFileReader.
            WaveStream reader = source.StartsWith("http", StringComparison.OrdinalIgnoreCase)
                ? new MediaFoundationReader(source)
                : new AudioFileReader(source);
            ISampleProvider chain = reader.ToSampleProvider();
            _eq = new TenBandEqSampleProvider(chain);
            for (int i = 0; i < _eqGains.Length; i++) _eq.SetGain(i, _eqEnabled ? _eqGains[i] : 0);
            chain = _eq;
            _norm = new LoudnessNormalizeSampleProvider(chain) { Enabled = NormalizeEnabled }; chain = _norm;
            _tap = new TapSampleProvider(chain); chain = _tap;
            var vol = new VolumeSampleProvider(chain) { Volume = (float)_vol };
            var outp = new WasapiOut();
            outp.PlaybackStopped += OnStopped;
            outp.Init(vol);
            outp.Play();
            if (gen != _gen) { // superseded while opening
                try { outp.Stop(); outp.Dispose(); reader.Dispose(); _eq?.Dispose(); } catch { }
                return;
            }
            _reader = reader; _volume = vol; _out = outp;
            _manualStop = false;
            IsPlaying = true;
            _posTimer.Start();
            Raise();
        }).ContinueWith(t => { if (t.IsFaulted && gen == _gen) { IsPlaying = false; Raise(); } },
            TaskScheduler.Default);
    }

    private static TenBandEqSampleProvider? _eq;

    private static LoudnessNormalizeSampleProvider? _norm;
    private static TapSampleProvider? _tap;
    public static bool NormalizeEnabled { get; set; } = false;
    private static readonly Dictionary<string, (string url, DateTime at)> _urlCache = new();
    private static DispatcherTimer? _sleep;

    private static void OnStopped(object? sender, StoppedEventArgs e)
    {
        if (_manualStop) return; // deliberate stop / track switch / seek
        var d = System.Windows.Application.Current?.Dispatcher;
        d?.BeginInvoke(() => { if (Repeat) ReplayCurrent(); else Next(); });
    }

    public static void PlayIndex(int i)
    {
        if (i < 0 || i >= Playlist.Count) return;
        Index = i;
        CoreNative.Call("music.history.add", JsonSerializer.Serialize(new { path = Playlist[i] }));
        CoreNative.Call("app_flags.set", JsonSerializer.Serialize(new { key = "music_resume", value = Playlist[i] }));
        PlaySource(Playlist[i], ++_gen);
        LoadMeta(Playlist[i]);
    }

    private static void ReplayCurrent()
    {
        if (UsingYouTube && YtCurrent is { } s) PlayYt(YtIndex);
        else if (CurrentPath is { } p) PlaySource(p, ++_gen);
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
            Raise();
            StartLyrics(m.Title, m.Artist, 0);
        }
        catch { /* best-effort; keep filename fallback */ }
    }

    public static void Toggle()
    {
        if (_out is null)
        {
            if (UsingYouTube) { if (YtResults.Count > 0) PlayYt(YtIndex < 0 ? 0 : YtIndex); }
            else if (Index < 0) { if (Playlist.Count > 0) PlayIndex(0); else if (YtResults.Count > 0) PlayYt(0); }
            else PlayIndex(Index);
            return;
        }
        if (IsPlaying) { _out.Pause(); IsPlaying = false; }
        else { _out.Play(); IsPlaying = true; _posTimer.Start(); }
        Raise();
    }

    public static void Stop() { DisposePlayback(); IsPlaying = false; _posTimer.Stop(); Raise(); }

    public static void Pause() { if (_out is { } o && IsPlaying) { o.Pause(); IsPlaying = false; _posTimer.Stop(); Raise(); } }

    // ---- sleep timer ----
    public static void SetSleepTimer(int minutes)
    {
        _sleep?.Stop();
        if (minutes <= 0) return;
        _sleep = new DispatcherTimer { Interval = TimeSpan.FromMinutes(minutes) };
        _sleep.Tick += (_, _) => { _sleep?.Stop(); Pause(); };
        _sleep.Start();
    }
    public static void CancelSleep() => _sleep?.Stop();

    // ---- stream URL prefetch (instant next) ----
    private static string? CachedUrl(string vid)
    {
        if (_urlCache.TryGetValue(vid, out var e) && (DateTime.UtcNow - e.at) < TimeSpan.FromHours(3)) return e.url;
        _urlCache.Remove(vid);
        return null;
    }
    private static void PrefetchNext()
    {
        if (!UsingYouTube || YtResults.Count < 2) return;
        int n = (YtIndex + 1 + YtResults.Count) % YtResults.Count;
        var vid = YtResults[n].VideoId;
        if (_urlCache.ContainsKey(vid)) return;
        _ = Task.Run(async () =>
        {
            try { var u = await YtmClient.GetAudioUrlAsync(vid); if (!string.IsNullOrEmpty(u)) _urlCache[vid] = (u!, DateTime.UtcNow); }
            catch { }
        });
    }

    // ---- spectrum (for the visualizer) ----
    /// Log-spaced magnitude bins (0..1, smoothed) from the tapped PCM, via a small radix-2 FFT.
    private static float[] _specSmooth = Array.Empty<float>();
    public static float[] GetSpectrum(int bands = 24)
    {
        var snap = _tap?.Snapshot(2048);
        if (_specSmooth.Length != bands) _specSmooth = new float[bands];
        if (snap is null || snap.Length < 512) { for (int i = 0; i < bands; i++) _specSmooth[i] *= 0.6f; return _specSmooth; }

        int n = 1; while (n * 2 <= snap.Length) n *= 2;         // largest power of two ≤ samples
        int off = snap.Length - n;                               // most recent window
        var re = new double[n]; var im = new double[n];
        for (int i = 0; i < n; i++)
        {
            double w = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (n - 1)); // Hann
            re[i] = snap[off + i] * w; im[i] = 0;
        }
        Fft(re, im);

        int sr = _tap!.WaveFormat.SampleRate;
        double nyq = sr / 2.0;
        double fLo = 40, fHi = Math.Min(15000, nyq);
        var outp = new float[bands];
        for (int b = 0; b < bands; b++)
        {
            double f0 = fLo * Math.Pow(fHi / fLo, b / (double)bands);
            double f1 = fLo * Math.Pow(fHi / fLo, (b + 1) / (double)bands);
            int k0 = Math.Max(1, (int)(f0 / nyq * (n / 2))), k1 = Math.Min(n / 2 - 1, (int)(f1 / nyq * (n / 2)));
            double m = 0; int cnt = 0;
            for (int k = k0; k <= k1 && k < n; k++) { m += Math.Sqrt(re[k] * re[k] + im[k] * im[k]); cnt++; }
            double mag = cnt > 0 ? m / cnt : 0;
            double v = Math.Min(1.0, Math.Log(1 + mag * 6) / Math.Log(1 + 6));
            _specSmooth[b] = _specSmooth[b] * 0.55f + (float)v * 0.45f;
            outp[b] = _specSmooth[b];
        }
        return outp;
    }

    // iterative in-place radix-2 Cooley–Tukey FFT (re/im length = power of two)
    private static void Fft(double[] re, double[] im)
    {
        int n = re.Length;
        for (int i = 1, j = 0; i < n; i++)
        {
            int bit = n >> 1;
            for (; (j & bit) != 0; bit >>= 1) j ^= bit;
            j ^= bit;
            if (i < j) { (re[i], re[j]) = (re[j], re[i]); (im[i], im[j]) = (im[j], im[i]); }
        }
        for (int len = 2; len <= n; len <<= 1)
        {
            double ang = -2 * Math.PI / len;
            double wr = Math.Cos(ang), wi = Math.Sin(ang);
            for (int i = 0; i < n; i += len)
            {
                double cr = 1, ci = 0;
                for (int k = 0; k < len / 2; k++)
                {
                    double ur = re[i + k], ui = im[i + k];
                    double vr = re[i + k + len / 2] * cr - im[i + k + len / 2] * ci;
                    double vi = re[i + k + len / 2] * ci + im[i + k + len / 2] * cr;
                    re[i + k] = ur + vr; im[i + k] = ui + vi;
                    re[i + k + len / 2] = ur - vr; im[i + k + len / 2] = ui - vi;
                    double ncr = cr * wr - ci * wi; ci = cr * wi + ci * wr; cr = ncr;
                }
            }
        }
    }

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
        if (Shuffle && Playlist.Count > 1) { int n; do { n = _rng.Next(Playlist.Count); } while (n == Index); PlayIndex(n); }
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
        var token = "yt:" + song.VideoId;
        Raise();
        StartLyrics(song.Title, song.Artist, 0);
        try
        {
            var url = CachedUrl(song.VideoId) ?? await YtmClient.GetAudioUrlAsync(song.VideoId);
            var art = await YtmClient.GetArtAsync(song.ThumbUrl);
            if (YtIndex != i || _metaFor != token) return; // superseded by a newer pick
            Meta = new TrackMeta(song.Title, song.Artist, song.Album, 0, 0, art);
            if (string.IsNullOrEmpty(url)) { IsPlaying = false; Raise(); return; }
            PlaySource(url, ++_gen);
            PrefetchNext();
        }
        catch { IsPlaying = false; Raise(); }
    }

    /// Replace the YouTube queue with fresh search results and start from the top.
    public static void SetYouTubeResults(List<YtmSong> results) { YtResults = results; YtIndex = -1; UsingYouTube = results.Count > 0; }

    /// Set a queue from a list of songs and immediately play one of them.
    public static void PlaySongs(List<YtmSong> songs, int index) { SetYouTubeResults(songs); if (index >= 0 && index < songs.Count) PlayYt(index); }

    /// Restore the last-played index (from app_flags) after a folder scan, without auto-playing.
    public static void RestoreResume()
    {
        try
        {
            using var doc = JsonDocument.Parse(CoreNative.Call("app_flags.get"));
            if (doc.RootElement.TryGetProperty("music_resume", out var v) && v.ValueKind == JsonValueKind.String)
            {
                int i = Playlist.IndexOf(v.GetString()!);
                if (i >= 0) Index = i;
            }
        }
        catch { }
    }

    public static void Seek(double seconds)
    {
        try
        {
            if (_reader is { } r) { r.CurrentTime = TimeSpan.FromSeconds(Math.Max(0, seconds)); Raise(); }
        }
        catch { }
    }
    public static void SetVolume(double v01) { _vol = Math.Clamp(v01, 0, 1); if (_volume is not null) _volume.Volume = (float)_vol; }
    public static double Volume => _vol;

    // ---- 10-band EQ ----
    private static bool _eqEnabled;
    public static bool EqEnabled { get => _eqEnabled; set { _eqEnabled = value; ApplyEq(); } }
    private static readonly double[] _eqGains = new double[10];
    public static double[] EqGains => (double[])_eqGains.Clone();
    public static void SetEqGain(int band, double db)
    {
        if (band < 0 || band >= _eqGains.Length) return;
        _eqGains[band] = Math.Clamp(db, -12, 12);
        _eq?.SetGain(band, _eqEnabled ? _eqGains[band] : 0);
    }
    public static void ApplyEq() { for (int i = 0; i < _eqGains.Length; i++) _eq?.SetGain(i, _eqEnabled ? _eqGains[i] : 0); }
    public static void ApplyEqPreset(double[] g) { for (int i = 0; i < _eqGains.Length && i < g.Length; i++) { _eqGains[i] = Math.Clamp(g[i], -12, 12); _eq?.SetGain(i, _eqEnabled ? _eqGains[i] : 0); } }
    public static void ResetEq() { for (int i = 0; i < _eqGains.Length; i++) { _eqGains[i] = 0; _eq?.SetGain(i, 0); } }

    // ---- Lyrics (LRCLib synced lines, line-level karaoke) ----
    public static event Action? LyricsChanged;
    public static IReadOnlyList<LrcLine> Lyrics { get; private set; } = Array.Empty<LrcLine>();
    private static CancellationTokenSource? _lrcCts;

    /// Index of the lyric line active at `pos` (-1 if none reached yet).
    public static int CurrentLineIndex(TimeSpan pos)
    {
        var l = Lyrics; int idx = -1;
        for (int i = 0; i < l.Count; i++) { if (l[i].Time <= pos) idx = i; else break; }
        return idx;
    }

    private static void StartLyrics(string title, string artist, double dur)
    {
        _lrcCts?.Cancel();
        var cts = new CancellationTokenSource(); _lrcCts = cts;
        Lyrics = Array.Empty<LrcLine>(); LyricsChanged?.Invoke();
        _ = LoadLyricsAsync(title, artist, dur, cts.Token);
    }

    private static async Task LoadLyricsAsync(string title, string artist, double dur, CancellationToken ct)
    {
        IReadOnlyList<LrcLine> res = new List<LrcLine>();
        try { res = await LrcClient.GetAsync(title, artist, dur, ct) ?? new List<LrcLine>(); }
        catch { }
        if (ct.IsCancellationRequested) return;
        Lyrics = res; LyricsChanged?.Invoke();
    }
}

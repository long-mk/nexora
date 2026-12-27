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
    public static event Action<string>? Failed;              // user-facing playback error
    public static string? LastError { get; private set; }
    private static void Fail(string msg)
    {
        LastError = msg;
        AppLog.Log("MusicPlayer.Fail: " + msg);
        var d = System.Windows.Application.Current?.Dispatcher;
        if (d is null || d.CheckAccess()) Failed?.Invoke(msg); else d.BeginInvoke(() => Failed?.Invoke(msg));
    }

    private static WasapiOut? _out;
    private static WaveStream? _reader;
    private static VolumeSampleProvider? _volume;
    private static double _vol = 1.0; // app plays at full; Windows system volume controls it (no in-app slider)
    private static volatile bool _manualStop;   // true while stopping/seeking/switching (suppress end-advance)
    private static int _gen;                    // playback generation, to drop superseded opens
    private static readonly object _playLock = new();
    private static readonly object _ctsLock = new();
    private static System.Threading.CancellationTokenSource? _playCts;
    private static DateTime _seekGraceUntil;

    private static System.Threading.CancellationToken ResetPlayCts()
    {
        lock (_ctsLock)
        {
            var prev = _playCts;
            var next = new System.Threading.CancellationTokenSource();
            _playCts = next;
            // Cancel without immediate Dispose so background tasks holding prev.Token never hit ObjectDisposedException.
            try { prev?.Cancel(); } catch { }
            return next.Token;
        }
    }

    private static void RunOnUi(Action a)
    {
        var d = System.Windows.Application.Current?.Dispatcher;
        if (d is null || d.CheckAccess()) a(); else d.BeginInvoke(a);
    }

    // Reliable YouTube playback via the in-process ffmpeg decoder (FfmpegNative). If its DLLs are
    // somehow unavailable, falls back to buffering to a temp file + MediaFoundationReader.
    private static string? _tempAudio;
    private static void PlayStream(string url, System.Threading.CancellationToken ct, string? videoId = null, bool fromCache = false)
    {
        DisposePlayback();
        IsPlaying = false;
        _posRun = false;
        _posSec = 0;
        _manualStop = false;
        int gen = ++_gen;
        Raise();
        if (FfmpegNative.Available) { PlayFfmpeg(url, gen, ct, 0, videoId, fromCache); return; }
        // Fallback (no ffmpeg): stream to a temp file, decode with MediaFoundationReader.
        _ = Task.Run(async () =>
        {
            string tmp = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "nexora_" + Guid.NewGuid().ToString("N") + ".m4a");
            bool ok = await YtmClient.DownloadStreamToFileAsync(url, tmp, ct).ConfigureAwait(false);
            if (ct.IsCancellationRequested || gen != _gen) { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } return; }
            if (!ok) { RunOnUi(() => { if (gen != _gen) return; IsPlaying = false; Fail("Không tải được luồng nhạc (mạng/YouTube lỗi)."); Raise(); }); return; }
            RunOnUi(() =>
            {
                if (gen != _gen) { try { if (File.Exists(tmp)) File.Delete(tmp); } catch { } return; }
                _tempAudio = tmp;
                PlaySource(tmp, gen);
            });
        });
    }

    public static List<string> Playlist { get; private set; } = new();
    public static int Index { get; private set; } = -1;
    public static bool IsPlaying { get; private set; }
    public enum RepeatMode { Off, All, One }
    public static RepeatMode Repeat { get; set; } = RepeatMode.Off;
    public static bool Shuffle { get; set; }
    private static readonly Random _rng = new();
    public static string? CurrentPath => (Index >= 0 && Index < Playlist.Count) ? Playlist[Index] : null;
    public static string CurrentName => CurrentPath is null ? "" : Path.GetFileNameWithoutExtension(CurrentPath!);

    // Smoothed playback position. The byte-based position (ff.PlaySeconds) only advances when WASAPI
    // pulls a fill buffer — with a 300 ms buffer that is chunky and makes the karaoke sweep jump/look
    // stiff. So we run a wall-clock anchored to the byte position and only re-anchor on state changes
    // or when drift exceeds a threshold, giving continuous per-frame motion.
    private static double _posSec;
    private static DateTime _posUtc;
    private static bool _posRun;

    private static double RawByteSeconds() =>
        _ff is { } ff ? ff.PlaySeconds
        : (_reader is { } r && r.WaveFormat.AverageBytesPerSecond > 0 ? r.Position / (double)r.WaveFormat.AverageBytesPerSecond : 0);

    private static void ReanchorPos() { _posSec = RawByteSeconds(); _posUtc = DateTime.UtcNow; _posRun = IsPlaying; }

    // Called each timer tick: nudge the wall-clock back onto the byte position if they diverge.
    private static void SyncPosDrift()
    {
        if (!(_posRun && IsPlaying)) return;
        if (DateTime.UtcNow < _seekGraceUntil) return; // let async FFmpeg DoSeek settle before re-anchoring
        double wall = _posSec + (DateTime.UtcNow - _posUtc).TotalSeconds;
        double byt = RawByteSeconds();
        if (Math.Abs(wall - byt) > 0.4) { _posSec = byt; _posUtc = DateTime.UtcNow; }
    }

    public static TimeSpan Position
    {
        get
        {
            if (_posRun && IsPlaying)
            {
                double s = _posSec + (DateTime.UtcNow - _posUtc).TotalSeconds;
                double d = Duration.TotalSeconds;
                if (d > 0 && s > d) s = d;
                return TimeSpan.FromSeconds(s);
            }
            return TimeSpan.FromSeconds(_posSec);
        }
    }
    public static TimeSpan Duration => _ff is { } ffd
        ? TimeSpan.FromSeconds(ffd.Duration)
        : (_reader is { } r2 && r2.Length > 0 && r2.WaveFormat.AverageBytesPerSecond > 0 ? TimeSpan.FromSeconds(r2.Length / (double)r2.WaveFormat.AverageBytesPerSecond) : TimeSpan.Zero);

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
    public static int QueueVersion { get; private set; }
    public static bool UsingYouTube { get; private set; }
    public static string? CurrentVideoId => YtCurrent?.VideoId;
    public static string CurrentTrackKey => UsingYouTube ? ("yt:" + (CurrentVideoId ?? "")) : ("local:" + (CurrentPath ?? ""));
    public static YtmSong? YtCurrent => (YtIndex >= 0 && YtIndex < YtResults.Count) ? YtResults[YtIndex] : null;

    private static readonly string[] Ext = { ".mp3", ".wav", ".m4a", ".flac", ".wma", ".aac", ".ogg" };

    public static string DefaultDir =>
        Settings.Str("music_dir", "") is { Length: > 0 } d ? d : Environment.GetFolderPath(Environment.SpecialFolder.MyMusic);

    static MusicPlayer()
    {
        _posTimer.Tick += (_, _) => { WatchStall(); SyncPosDrift(); CheckDeviceChanged(); Raise(); };
    }

    // Belt-and-suspenders: if playback is "playing" but the position stops advancing (a stall that neither
    // ffmpeg's timeout nor EOF caught), give up on the track after ~15s and move on instead of freezing forever.
    private static TimeSpan _lastPos;
    private static int _stall;
    private static void WatchStall()
    {
        if (!IsPlaying) { _stall = 0; return; }
        var p = Position;
        if (p == _lastPos && p != TimeSpan.Zero) { if (++_stall >= 30) { _stall = 0; _lastPos = default; Fail("Phát bị đứng — bỏ qua bài này."); Next(); } }
        else { _stall = 0; _lastPos = p; }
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
        WasapiOut? o; WaveStream? r; FfmpegNative? ff; string? t;
        lock (_playLock)
        {
            _manualStop = true;
            o = _out; r = _reader; ff = _ff; t = _tempAudio;
            _out = null; _reader = null; _volume = null; _ff = null; _tempAudio = null;
        }
        try { if (o is not null) { o.PlaybackStopped -= OnStopped; o.Stop(); o.Dispose(); } } catch { }
        try { ff?.Dispose(); } catch { }   // stops the decode thread + frees the ffmpeg contexts
        try { r?.Dispose(); } catch { }
        if (t is not null) { try { System.IO.File.Delete(t); } catch { } }
    }

    /// Open + play a source (http URL or local file) off the UI thread; ignore if superseded.
    private static FfmpegNative? _ff;
    private static string? _ffUrl;                 // url the current ffmpeg stream was opened with (for device-change restart)
    private static string? _activeDeviceId;         // default render endpoint id captured when the chain started
    public static bool AllowExclusive { get; set; } = false;  // exclusive bypasses the mixer but mutes other apps; this device rejects it and the residual hiss is source-side, so default off (stable shared)
    public static bool ExclusiveActive { get; private set; }   // whether the current output is running in exclusive mode

    // Build the DSP chain from a WaveStream reader and start WASAPI output.
    private static void StartChain(WaveStream reader, int gen)
    {
        ISampleProvider chain = reader.ToSampleProvider();
        _norm = new LoudnessNormalizeSampleProvider(chain) { Enabled = NormalizeEnabled }; chain = _norm;
        _tap = new TapSampleProvider(chain); chain = _tap;
        // ffmpeg output is already float at the device mix rate, so this resample is normally a no-op;
        // it only engages for other sources (e.g. a local file) whose rate differs from the device.
        int devRate = DefaultRenderMixRate();
        if (devRate > 0 && chain.WaveFormat.SampleRate != devRate)
            chain = new WdlResamplingSampleProvider(chain, devRate);
        var vol = new VolumeSampleProvider(chain) { Volume = (float)_vol };

        // WasapiOut: try EXCLUSIVE mode first (bypasses the Windows mixer + driver effects, which is the
        // usual source of a constant hiss when the decoded data itself is provably clean). If the device
        // rejects the format / the stream is busy, fall back to shared mode so playback never breaks.
        if (gen != _gen) { try { reader.Dispose(); } catch { } return; }
        WasapiOut outp = null!;
        bool exclusive = false;
        if (AllowExclusive)
        {
            try
            {
                using var en = new NAudio.CoreAudioApi.MMDeviceEnumerator();
                using var dev = en.GetDefaultAudioEndpoint(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.Role.Multimedia);
                // Realtek/consumer cards support EXCLUSIVE only for integer PCM (not IEEE float), so feed
                // the float chain through a 16-bit PCM converter to get an exclusive-capable format.
                var eo = new WasapiOut(dev, NAudio.CoreAudioApi.AudioClientShareMode.Exclusive, true, 0);
                eo.Init(vol.ToWaveProvider16());
                outp = eo; exclusive = true;
            }
            catch (Exception ex) { AppLog.Log("exclusive init failed: " + ex.GetType().Name + ": " + ex.Message); outp = null!; }
        }
        if (outp is null)
        {
            // shared mode, 300 ms buffer → headroom against underrun crackle
            outp = new WasapiOut(NAudio.CoreAudioApi.AudioClientShareMode.Shared, 300);
            outp.Init(vol);
        }
        // Check superseded BEFORE calling Play() so stale audio never briefly bleeds over the new track.
        if (gen != _gen)
        {
            try { outp.Dispose(); reader.Dispose(); } catch { }
            return;
        }
        lock (_playLock)
        {
            _reader = reader; _volume = vol; _out = outp;
            _activeDeviceId = CurrentDefaultRenderId();
            _manualStop = false;
        }
        ExclusiveActive = exclusive;
        AppLog.Log("WASAPI output: " + (exclusive ? "EXCLUSIVE" : "shared (exclusive unavailable)"));
        outp.PlaybackStopped += OnStopped;
        outp.Play();
        IsPlaying = true;
        ReanchorPos();
        _posTimer.Start();
        Raise();
    }

    // Sample rate of the default render endpoint's WASAPI mix format (0 on any failure).
    private static int DefaultRenderMixRate()
    {
        try
        {
            using var en = new NAudio.CoreAudioApi.MMDeviceEnumerator();
            using var dev = en.GetDefaultAudioEndpoint(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.Role.Multimedia);
            return dev.AudioClient.MixFormat.SampleRate;
        }
        catch { return 0; }
    }

    // ID of the current default render endpoint (null on failure). Used to detect hotplug / device switch.
    private static string? CurrentDefaultRenderId()
    {
        try
        {
            using var en = new NAudio.CoreAudioApi.MMDeviceEnumerator();
            using var dev = en.GetDefaultAudioEndpoint(NAudio.CoreAudioApi.DataFlow.Render, NAudio.CoreAudioApi.Role.Multimedia);
            return dev.ID;
        }
        catch { return null; }
    }

    // WasapiOut binds to the device that was default when it was created. When the user plugs in
    // headphones / switches output, the running stream keeps feeding the old (now silent) endpoint.
    // Poll every ~2s (4 ticks of the 500ms timer) to avoid allocating COM enumerators too frequently.
    private static int _devCheckTick;
    private static void CheckDeviceChanged()
    {
        if (!IsPlaying || _ff is null || _ffUrl is null || _activeDeviceId is null) return;
        if (++_devCheckTick < 4) return;
        _devCheckTick = 0;
        var now = CurrentDefaultRenderId();
        if (now is null || now == _activeDeviceId) return;
        RestartOnDevice();
    }

    private static void RestartOnDevice()
    {
        var url = _ffUrl;
        if (string.IsNullOrEmpty(url)) return;
        var pos = Position.TotalSeconds;
        var gen = ++_gen;
        var ct = ResetPlayCts();
        DisposePlayback();
        IsPlaying = false;
        Raise();
        PlayFfmpeg(url, gen, ct, pos);
    }

    // Play a YouTube stream via the in-process ffmpeg decoder (bundled shared DLLs → single process).
    // The ffmpeg open + stream-probe runs on a background thread so the UI never freezes on a slow network.
    private static void PlayFfmpeg(string url, int gen, System.Threading.CancellationToken ct, double startSeconds = 0, string? videoId = null, bool fromCache = false)
    {
        _ffUrl = url;
        _ = Task.Run(async () =>
        {
            FfmpegNative ff;
            int tr = DefaultRenderMixRate(); if (tr <= 0) tr = 48000;
            try { ff = new FfmpegNative(url, startSeconds, tr, ct); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            catch (Exception ex)
            {
                // If a cached googlevideo URL expired/403'd, evict it and retry once with a fresh URL.
                if (fromCache && !string.IsNullOrEmpty(videoId) && !ct.IsCancellationRequested && gen == _gen)
                {
                    lock (_urlCacheLock) _urlCache.Remove(videoId!);
                    var fresh = await YtmClient.GetAudioUrlAsync(videoId!, ct).ConfigureAwait(false);
                    if (!string.IsNullOrEmpty(fresh) && !ct.IsCancellationRequested && gen == _gen)
                    {
                        RunOnUi(() => { if (gen == _gen && !ct.IsCancellationRequested) PlayFfmpeg(fresh!, gen, ct, startSeconds, videoId, fromCache: false); });
                        return;
                    }
                }
                RunOnUi(() => { if (gen != _gen) return; IsPlaying = false; _posTimer.Stop(); Fail("Không mở được luồng: " + ex.Message); Raise(); });
                return;
            }
            if (gen != _gen || ct.IsCancellationRequested) { try { ff.Dispose(); } catch { } return; }
            RunOnUi(() =>
            {
                if (gen != _gen || ct.IsCancellationRequested) { try { ff.Dispose(); } catch { } return; }
                _ff = ff; StartChain(ff.Reader, gen);
            });
        });
    }

    private static void PlaySource(string source, int gen)
    {
        DisposePlayback();
        IsPlaying = false;
        _posRun = false;
        Raise();
        Task.Run(() =>
        {
            WaveStream reader;
            if (source.StartsWith("http", StringComparison.OrdinalIgnoreCase))
            {
                reader = null!;
                for (int attempt = 0; attempt < 4 && reader is null; attempt++)
                {
                    if (gen != _gen) return;
                    try { reader = new MediaFoundationReader(source); }
                    catch { reader = null!; if (attempt < 3) System.Threading.Thread.Sleep(400); }
                }
                if (reader is null) throw new InvalidOperationException("MF open failed");
            }
            else if (source.EndsWith(".m4a", StringComparison.OrdinalIgnoreCase)) reader = new MediaFoundationReader(source);
            else reader = new AudioFileReader(source);
            if (gen != _gen) { try { reader.Dispose(); } catch { } return; }
            // Marshal StartChain onto the UI thread so _posTimer.Start() and playback fields stay UI-thread owned.
            RunOnUi(() =>
            {
                if (gen != _gen) { try { reader.Dispose(); } catch { } return; }
                StartChain(reader, gen);
            });
        }).ContinueWith(t =>
        {
            if (t.IsFaulted && gen == _gen)
                RunOnUi(() => { if (gen != _gen) return; IsPlaying = false; _posTimer.Stop(); Fail("Không phát được file/luồng: " + (t.Exception?.InnerException?.Message ?? t.Exception?.Message ?? "lỗi")); Raise(); });
        }, TaskScheduler.Default);
    }

    private static LoudnessNormalizeSampleProvider? _norm;
    private static TapSampleProvider? _tap;
    public static bool NormalizeEnabled { get; set; } = false;
    private static readonly object _urlCacheLock = new();
    private static readonly Dictionary<string, (string url, DateTime at)> _urlCache = new();
    private static DispatcherTimer? _sleep;

    public static void ClearUrlCache() { lock (_urlCacheLock) _urlCache.Clear(); }

    private static void OnStopped(object? sender, StoppedEventArgs e)
    {
        if (_manualStop) return; // deliberate stop / track switch / seek
        if (e.Exception is not null)
        {
            RunOnUi(() =>
            {
                IsPlaying = false;
                _posRun = false;
                _posTimer.Stop();
                Fail("Lỗi thiết bị âm thanh: " + e.Exception.Message);
                Raise();
            });
            return;
        }
        RunOnUi(() => { if (Repeat == RepeatMode.One) ReplayCurrent(); else Next(auto: true); });
    }

    public static void PlayIndex(int i)
    {
        if (i < 0 || i >= Playlist.Count) return;
        UsingYouTube = false;
        YtIndex = -1;
        Index = i;
        CoreNative.Call("music.history.add", JsonSerializer.Serialize(new { path = Playlist[i] }));
        CoreNative.Call("app_flags.set", JsonSerializer.Serialize(new { key = "music_resume", value = Playlist[i] }));
        ResetPlayCts();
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
        if (IsPlaying) { _posSec = Position.TotalSeconds; _posRun = false; _out.Pause(); IsPlaying = false; _posTimer.Stop(); }
        else { _out.Play(); IsPlaying = true; ReanchorPos(); _posTimer.Start(); }
        Raise();
    }

    public static void Stop() { _ = ResetPlayCts(); ++_gen; DisposePlayback(); IsPlaying = false; _posRun = false; _posSec = 0; _posTimer.Stop(); Raise(); }

    public static void Pause()
    {
        if (_out is { } o && IsPlaying) { _posSec = Position.TotalSeconds; _posRun = false; o.Pause(); IsPlaying = false; _posTimer.Stop(); Raise(); }
    }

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
        lock (_urlCacheLock)
        {
            if (_urlCache.TryGetValue(vid, out var e) && (DateTime.UtcNow - e.at) < TimeSpan.FromHours(3)) return e.url;
            _urlCache.Remove(vid);
            return null;
        }
    }
    private static void PrefetchNext()
    {
        if (!UsingYouTube || YtResults.Count < 2 || Shuffle) return;
        if (Repeat == RepeatMode.Off && YtIndex >= YtResults.Count - 1) return;
        int n = (YtIndex + 1 + YtResults.Count) % YtResults.Count;
        var vid = YtResults[n].VideoId;
        lock (_urlCacheLock) { if (_urlCache.ContainsKey(vid)) return; }
        _ = Task.Run(async () =>
        {
            try
            {
                var u = await YtmClient.GetAudioUrlAsync(vid).ConfigureAwait(false);
                if (!string.IsNullOrEmpty(u)) { lock (_urlCacheLock) _urlCache[vid] = (u!, DateTime.UtcNow); }
            }
            catch { }
        });
    }

    // ---- spectrum (for the visualizer) ----
    /// Log-spaced magnitude bins (0..1, smoothed) from the tapped PCM, via a small radix-2 FFT.
    private static float[] _specSmooth = Array.Empty<float>();
    private static double[] _fftRe = Array.Empty<double>();
    private static double[] _fftIm = Array.Empty<double>();
    private static float[] _specOut = Array.Empty<float>();
    private static (int k0, int k1)[] _specBins = Array.Empty<(int, int)>();
    private static int _specBinsN, _specBinsSr, _specBinsBands;
    public static float[] GetSpectrum(int bands = 24)
    {
        var snap = _tap?.Snapshot(2048);
        if (_specSmooth.Length != bands) _specSmooth = new float[bands];
        if (snap is null || snap.Length < 512) { for (int i = 0; i < bands; i++) _specSmooth[i] *= 0.6f; return _specSmooth; }

        int n = 1; while (n * 2 <= snap.Length) n *= 2;         // largest power of two ≤ samples
        int off = snap.Length - n;                               // most recent window
        if (_fftRe.Length != n) { _fftRe = new double[n]; _fftIm = new double[n]; }
        var re = _fftRe; var im = _fftIm;
        for (int i = 0; i < n; i++)
        {
            double w = 0.5 - 0.5 * Math.Cos(2 * Math.PI * i / (n - 1)); // Hann
            re[i] = snap[off + i] * w; im[i] = 0;
        }
        Fft(re, im);

        int sr = _tap!.WaveFormat.SampleRate;
        if (_specBinsBands != bands || _specBinsN != n || _specBinsSr != sr)
        {
            _specBinsBands = bands; _specBinsN = n; _specBinsSr = sr;
            _specBins = new (int, int)[bands];
            double nyq = sr / 2.0;
            double fLo = 40, fHi = Math.Min(15000, nyq);
            for (int b = 0; b < bands; b++)
            {
                double f0 = fLo * Math.Pow(fHi / fLo, b / (double)bands);
                double f1 = fLo * Math.Pow(fHi / fLo, (b + 1) / (double)bands);
                _specBins[b] = (Math.Max(1, (int)(f0 / nyq * (n / 2))), Math.Min(n / 2 - 1, (int)(f1 / nyq * (n / 2))));
            }
        }
        if (_specOut.Length != bands) _specOut = new float[bands];
        var outp = _specOut;
        double invLog7 = 1.0 / Math.Log(7.0);
        for (int b = 0; b < bands; b++)
        {
            var (k0, k1) = _specBins[b];
            double m = 0; int cnt = 0;
            for (int k = k0; k <= k1 && k < n; k++) { m += Math.Sqrt(re[k] * re[k] + im[k] * im[k]); cnt++; }
            double mag = cnt > 0 ? m / cnt : 0;
            double v = Math.Min(1.0, Math.Log(1 + mag * 6) * invLog7);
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

    public static void Next(bool auto = false)
    {
        if (UsingYouTube)
        {
            if (YtResults.Count == 0) return;
            // Auto-advance with repeat OFF and no shuffle → stop at the last track (don't loop the list).
            if (auto && Repeat == RepeatMode.Off && !Shuffle && YtIndex >= YtResults.Count - 1)
            {
                Stop(); return;
            }
            if (Shuffle && YtResults.Count > 1) { int n; do { n = _rng.Next(YtResults.Count); } while (n == YtIndex); PlayYt(n); }
            else PlayYt((YtIndex + 1 + YtResults.Count) % YtResults.Count);
            return;
        }
        if (Playlist.Count == 0) return;
        if (auto && Repeat == RepeatMode.Off && !Shuffle && Index >= Playlist.Count - 1) { Stop(); return; }
        if (Shuffle && Playlist.Count > 1) { int n; do { n = _rng.Next(Playlist.Count); } while (n == Index); PlayIndex(n); }
        else PlayIndex((Index + 1 + Playlist.Count) % Playlist.Count);
    }

    public static void Prev()
    {
        // Standard player UX: if past 3 seconds into the track, restart it instead of jumping back.
        if (Position.TotalSeconds > 3.0 && (_out is not null || _ff is not null))
        {
            Seek(0);
            return;
        }
        if (UsingYouTube) { if (YtResults.Count > 0) PlayYt((YtIndex - 1 + YtResults.Count) % YtResults.Count); return; }
        if (Playlist.Count > 0) PlayIndex((Index - 1 + Playlist.Count) % Playlist.Count);
    }

    private static bool IsValidSong(YtmSong? s) => s is not null && s.VideoId is { Length: 11 };

    /// Play a YouTube Music search result: resolve its plain stream URL + artwork in parallel, then stream immediately.
    private static int _ytPickSeq;
    public static async void PlayYt(int i)
    {
        if (i < 0 || i >= YtResults.Count) return;
        var song = YtResults[i];
        if (!IsValidSong(song))
        {
            Fail($"Mục này không phải bài hát hợp lệ ({song.Title}).");
            return;
        }
        UsingYouTube = true;
        YtIndex = i;
        int pick = ++_ytPickSeq;
        // Cancel any previous in-flight open/download right away.
        DisposePlayback();
        IsPlaying = false;
        _posRun = false;
        _posSec = 0;
        var ct = ResetPlayCts();
        Meta = new TrackMeta(song.Title, song.Artist, song.Album, 0, 0, null);
        _metaFor = "yt:" + song.VideoId;
        var token = _metaFor;
        Raise();
        StartLyrics(song.Title, song.Artist, YtmClient.ParseDuration(song.Duration), song.VideoId);
        // Fetch cover art concurrently so slow artwork NEVER delays audio playback.
        _ = Task.Run(async () =>
        {
            try
            {
                var art = await YtmClient.GetArtAsync(song.ThumbUrl, ct).ConfigureAwait(false);
                if (art is null || pick != _ytPickSeq || _metaFor != token) return;
                RunOnUi(() => { if (pick != _ytPickSeq || _metaFor != token) return; Meta = new TrackMeta(song.Title, song.Artist, song.Album, 0, 0, art); Raise(); });
            }
            catch { }
        });
        try
        {
            var cached = CachedUrl(song.VideoId);
            bool fromCache = cached is not null;
            var url = cached ?? await YtmClient.GetAudioUrlAsync(song.VideoId, ct).ConfigureAwait(false);
            RunOnUi(() =>
            {
                if (pick != _ytPickSeq || _metaFor != token || ct.IsCancellationRequested) return; // superseded by a newer pick
                if (string.IsNullOrEmpty(url)) { IsPlaying = false; Fail("Không lấy được luồng nhạc cho bài này (có thể cần đăng nhập lại YouTube)."); Raise(); return; }
                LastError = null;
                PlayStream(url!, ct, song.VideoId, fromCache); // reuse ct so cover art download isn't cancelled!
                PrefetchNext();
            });
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex) { RunOnUi(() => { if (pick == _ytPickSeq) { IsPlaying = false; Fail("Lỗi phát: " + ex.Message); Raise(); } }); }
    }

    /// Replace the YouTube queue with valid songs only (never artists/playlists/albums).
    public static void SetYouTubeResults(List<YtmSong> results)
    {
        var clean = new List<YtmSong>();
        foreach (var s in results) if (IsValidSong(s)) clean.Add(s);
        YtResults = clean;
        YtIndex = -1;
        UsingYouTube = clean.Count > 0;
        QueueVersion++;
    }

    /// Clear the entire YouTube queue and stop playback if currently playing from YouTube.
    public static void ClearQueue()
    {
        YtResults.Clear();
        YtIndex = -1;
        QueueVersion++;
        if (UsingYouTube) Stop();
        else Raise();
    }

    // ---- real queue: append / remove / reorder the play queue ----
    public static void Enqueue(YtmSong song)
    {
        if (!IsValidSong(song)) return;
        YtResults.Add(song); UsingYouTube = true; if (YtIndex < 0) YtIndex = 0; QueueVersion++; Raise();
    }
    public static void EnqueueRange(IEnumerable<YtmSong> songs)
    {
        int added = 0;
        foreach (var s in songs) if (IsValidSong(s)) { YtResults.Add(s); added++; }
        if (added == 0) return;
        UsingYouTube = true; if (YtIndex < 0) YtIndex = 0; QueueVersion++; Raise();
    }

    public static void RemoveFromQueue(int i)
    {
        if (i < 0 || i >= YtResults.Count) return;
        bool wasCurrent = i == YtIndex;
        YtResults.RemoveAt(i);
        QueueVersion++;
        if (i < YtIndex) YtIndex--;
        else if (wasCurrent)
        {
            if (YtResults.Count == 0) { YtIndex = -1; Stop(); return; }
            YtIndex = Math.Min(i, YtResults.Count - 1);
            PlayYt(YtIndex); // removed the playing track → advance to the next in place
            return;
        }
        Raise();
    }

    public static void MoveInQueue(int from, int to)
    {
        if (from < 0 || from >= YtResults.Count || to < 0 || to >= YtResults.Count || from == to) return;
        var s = YtResults[from]; YtResults.RemoveAt(from); YtResults.Insert(to, s);
        QueueVersion++;
        if (YtIndex == from) YtIndex = to;
        else if (from < YtIndex && to >= YtIndex) YtIndex--;
        else if (from > YtIndex && to <= YtIndex) YtIndex++;
        Raise();
    }

    /// Set a queue from a list of songs (filtering to valid tracks) and immediately play one of them.
    public static void PlaySongs(List<YtmSong> songs, int index)
    {
        var target = (index >= 0 && index < songs.Count) ? songs[index] : null;
        SetYouTubeResults(songs);
        if (target is null || !IsValidSong(target)) return;
        int newIdx = YtResults.IndexOf(target);
        if (newIdx >= 0) PlayYt(newIdx);
    }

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
        double dur = Duration.TotalSeconds;
        seconds = dur > 0 ? Math.Clamp(seconds, 0, dur) : Math.Max(0, seconds);
        if (_ff is { } ff)
        {
            try { ff.Seek(seconds); } catch { }
            _posSec = seconds; _posUtc = DateTime.UtcNow; _posRun = IsPlaying;
            _seekGraceUntil = DateTime.UtcNow.AddSeconds(1.0); // prevent SyncPosDrift snapping back before DecodeLoop seeks
            Raise();
            return;
        } // in-place, no restart
        try
        {
            if (_reader is { } r) { r.CurrentTime = TimeSpan.FromSeconds(seconds); ReanchorPos(); Raise(); }
        }
        catch { }
    }
    public static void SetVolume(double v01) { _vol = Math.Clamp(v01, 0, 1); if (_volume is not null) _volume.Volume = (float)_vol; }
    public static double Volume => _vol;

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

    private static void StartLyrics(string title, string artist, double dur, string? videoId = null)
    {
        _lrcCts?.Cancel();
        var cts = new CancellationTokenSource(); _lrcCts = cts;
        Lyrics = Array.Empty<LrcLine>(); LyricsChanged?.Invoke();
        _ = LoadLyricsAsync(title, artist, dur, videoId, cts.Token);
    }

    private static async Task LoadLyricsAsync(string title, string artist, double dur, string? videoId, CancellationToken ct)
    {
        IReadOnlyList<LrcLine> res = new List<LrcLine>();
        // Prefer a word-level source (exact per-word timing → karaoke matches the singing 1:1).
        // Better Lyrics proxy needs a videoId; fall back to LRCLib (line-level) when unavailable.
        if (!string.IsNullOrEmpty(videoId))
        {
            try { res = await BetterLyricsClient.GetAsync(videoId!, title, artist, dur, ct) ?? new List<LrcLine>(); }
            catch { }
        }
        if (res.Count == 0 && !ct.IsCancellationRequested)
        {
            try { res = await LrcClient.GetAsync(title, artist, dur, ct) ?? new List<LrcLine>(); }
            catch { }
        }
        if (ct.IsCancellationRequested) return;
        Lyrics = res; LyricsChanged?.Invoke();
    }
}

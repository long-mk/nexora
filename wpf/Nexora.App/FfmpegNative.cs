using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;
using FFmpeg.AutoGen;
using NAudio.Wave;

namespace Nexora.App;

/// In-process FFmpeg decoder (FFmpeg.AutoGen + bundled shared DLLs) → PCM s16le/44100/stereo feeding the
/// NAudio chain. Runs as ONE process (no ffmpeg.exe helper). A dedicated decode thread fills a ring buffer,
/// so the WASAPI render thread never blocks on network/decode → no underrun glitches on jitter; and all
/// ffmpeg calls happen on that single thread → thread-safe.
public sealed unsafe class FfmpegNative : Stream
{
    private AVFormatContext* _fmt;
    private AVCodecContext* _ctx;
    private SwrContext* _swr;
    private AVPacket* _pkt;
    private AVFrame* _frame;
    private int _audioIdx = -1;
    private string? _tempFile;

    private const int Chan = 2;
    private const string ChromeUA = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36";
    private readonly int _outRate;          // output sample rate = device mix rate (resampled once in swr)
    private readonly long BytesPerSec;      // _outRate * Chan * 4 (IEEE float)

    // decode-thread-owned scratch (single frame PCM); float output = 4 bytes/sample
    private readonly byte[] _outBuf = new byte[16384 * Chan * 4];

    // ring buffer (producer=decode thread, consumer=audio thread). 4 MB ≈ 10.7 s at 48 kHz stereo float.
    private readonly object _rbLock = new();
    private readonly byte[] _rb = new byte[4 * 1024 * 1024];
    private int _rbHead, _rbTail, _rbLen;
    private bool _rbEof;

    private volatile bool _stop;
    private volatile bool _seekReq;
    private volatile bool _draining;
    private double _seekVal;
    private double _start;
    private long _bytesOut;
    private double _durationSec;
    private Thread? _thread;
    private bool _swrDraining;

    /// Best-effort cleanup of orphaned temp audio files left behind by prior crashes.
    public static void CleanupStaleTempFiles()
    {
        try
        {
            string tmp = Path.GetTempPath();
            var cutoff = DateTime.UtcNow.AddMinutes(-30);
            foreach (var f in Directory.EnumerateFiles(tmp, "nexora_*.m4a"))
            {
                try { if (File.GetLastWriteTimeUtc(f) < cutoff) File.Delete(f); } catch { }
            }
        }
        catch { }
    }

    public double Duration => _durationSec;
    public double PlaySeconds => _start + Interlocked.Read(ref _bytesOut) / (double)BytesPerSec;
    public WaveStream Reader => new RawSourceWaveStream(this, WaveFormat.CreateIeeeFloatWaveFormat(_outRate, Chan));

    private static string BinDir
    {
        get
        {
            foreach (var dir in CandidateDirs())
                if (File.Exists(Path.Combine(dir, "avcodec-63.dll")) || File.Exists(Path.Combine(dir, "avcodec-62.dll")))
                    return dir;
            return AppContext.BaseDirectory;
        }
    }
    private static System.Collections.Generic.IEnumerable<string> CandidateDirs()
    {
        yield return AppContext.BaseDirectory;
        yield return Path.Combine(AppContext.BaseDirectory, "ffbin");
        string? exeDir = null;
        try { var ep = Environment.ProcessPath; if (!string.IsNullOrEmpty(ep)) exeDir = Path.GetDirectoryName(ep); } catch { }
        if (!string.IsNullOrEmpty(exeDir)) { yield return exeDir!; yield return Path.Combine(exeDir!, "ffbin"); }
    }
    public static bool Available
    {
        get
        {
            foreach (var dir in CandidateDirs())
                if (File.Exists(Path.Combine(dir, "avcodec-63.dll")) || File.Exists(Path.Combine(dir, "avcodec-62.dll")))
                    return true;
            return false;
        }
    }

    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetDllDirectory(string? lpPathName);
    [DllImport("kernel32", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern IntPtr LoadLibraryEx(string lpFileName, IntPtr hFile, uint dwFlags);
    private const uint LOAD_WITH_ALTERED_SEARCH_PATH = 0x00000008;
    private static readonly object _dllLock = new();
    private static bool _dllDirSet;
    private static void EnsureDllSearchPath()
    {
        lock (_dllLock)
        {
            if (_dllDirSet) return;
            try { SetDllDirectory(BinDir); } catch { }
            // The minimal CI ffmpeg build links the mingw-w64 runtime dynamically (libgcc_s_seh,
            // libwinpthread, zlib, ...). Those deps are shipped in ffbin; pre-load them by full path
            // (LOAD_WITH_ALTERED_SEARCH_PATH) so the ffmpeg DLLs find them already resident by base name.
            // Without this, LoadLibrary(avformat) fails with ERROR_MOD_NOT_FOUND and FFmpeg.AutoGen turns
            // every symbol into a stub that throws "Specified method is not supported".
            try
            {
                foreach (var f in Directory.GetFiles(BinDir, "*.dll"))
                {
                    var name = Path.GetFileName(f);
                    if (name.StartsWith("avcodec", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("avformat", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("avutil", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("avdevice", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("avfilter", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("swresample", StringComparison.OrdinalIgnoreCase) ||
                        name.StartsWith("swscale", StringComparison.OrdinalIgnoreCase))
                        continue;
                    LoadLibraryEx(f, IntPtr.Zero, LOAD_WITH_ALTERED_SEARCH_PATH);
                }
            }
            catch { }
            _dllDirSet = true;
        }
    }

    public FfmpegNative(string urlOrPath, double startSeconds = 0, int targetRate = 48000, CancellationToken ct = default)
    {
        _outRate = targetRate > 0 ? targetRate : 48000;
        BytesPerSec = (long)_outRate * Chan * 4;
        EnsureDllSearchPath();
        ffmpeg.RootPath = BinDir;
        try { ffmpeg.av_log_set_level(ffmpeg.AV_LOG_ERROR); } catch { /* minimal build may not export av_log_set_level */ }

        // Preferred path: stream the track directly to a temp file (cancellable, no giant byte[] in RAM)
        // and decode from DISK → no real-time network jitter → no reconnect-induced crackle.
        // Fallback path: if the download or file-open fails for any reason, open the URL directly (with
        // reconnect) so playback ALWAYS starts. The minimal build supports both `file` and `https/tls/schannel`.
        bool downloaded = false;
        _tempFile = Path.Combine(Path.GetTempPath(), "nexora_" + Guid.NewGuid().ToString("N") + ".m4a");
        for (int attempt = 0; attempt < 3 && !downloaded; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try { downloaded = YtmClient.DownloadStreamToFileAsync(urlOrPath, _tempFile, ct).GetAwaiter().GetResult(); }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { TryDeleteTemp(); throw; }
            catch { downloaded = false; }
            if (!downloaded && attempt < 2)
            {
                try { System.Threading.Tasks.Task.Delay(300, ct).GetAwaiter().GetResult(); }
                catch (OperationCanceledException) { TryDeleteTemp(); throw; }
            }
        }

        ct.ThrowIfCancellationRequested();
        AVFormatContext* fmt = null;
        int rc = -1;
        if (downloaded && _tempFile is not null)
        {
            rc = ffmpeg.avformat_open_input(&fmt, _tempFile, null, null);
        }
        if (rc < 0)
        {
            TryDeleteTemp();
            ct.ThrowIfCancellationRequested();
            AVDictionary* opts = null;
            ffmpeg.av_dict_set(&opts, "timeout", "12000000", 0);
            ffmpeg.av_dict_set(&opts, "rw_timeout", "12000000", 0);
            ffmpeg.av_dict_set(&opts, "reconnect", "1", 0);
            ffmpeg.av_dict_set(&opts, "reconnect_streamed", "1", 0);
            ffmpeg.av_dict_set(&opts, "reconnect_delay_max", "5", 0);
            ffmpeg.av_dict_set(&opts, "user_agent", ChromeUA, 0);
            rc = ffmpeg.avformat_open_input(&fmt, urlOrPath, null, &opts);
            ffmpeg.av_dict_free(&opts);
        }
        if (rc < 0) throw new InvalidOperationException("avformat_open_input failed: " + rc);
        _fmt = fmt;
        try
        {
            if (ffmpeg.avformat_find_stream_info(_fmt, null) < 0) throw new InvalidOperationException("find_stream_info failed");
            _audioIdx = ffmpeg.av_find_best_stream(_fmt, AVMediaType.AVMEDIA_TYPE_AUDIO, -1, -1, null, 0);
            if (_audioIdx < 0) throw new InvalidOperationException("no audio stream");
            if (_fmt->duration > 0) _durationSec = _fmt->duration / (double)ffmpeg.AV_TIME_BASE;

            AVCodecParameters* par = _fmt->streams[_audioIdx]->codecpar;
            AVCodec* dec = ffmpeg.avcodec_find_decoder(par->codec_id);
            if (dec is null) throw new InvalidOperationException("no decoder for stream");
            _ctx = ffmpeg.avcodec_alloc_context3(dec);
            ffmpeg.avcodec_parameters_to_context(_ctx, par);
            if (ffmpeg.avcodec_open2(_ctx, dec, null) < 0) throw new InvalidOperationException("avcodec_open2 failed");

            AVChannelLayout outL; ffmpeg.av_channel_layout_default(&outL, Chan);
            int srcRate = _ctx->sample_rate > 0 ? _ctx->sample_rate : _outRate;
            // Output packed IEEE float at the device rate: swr does the one high-quality resample here
            // (on the decode thread), so no 16-bit quantization and no second resampler on the render thread.
            SwrContext* swr = null;
            if (ffmpeg.swr_alloc_set_opts2(&swr, &outL, AVSampleFormat.AV_SAMPLE_FMT_FLT, _outRate,
                    &_ctx->ch_layout, _ctx->sample_fmt, srcRate, 0, null) < 0 || swr is null)
            { ffmpeg.av_channel_layout_uninit(&outL); throw new InvalidOperationException("swr_alloc_set_opts2 failed"); }
            _swr = swr;
            if (ffmpeg.swr_init(_swr) < 0) throw new InvalidOperationException("swr_init failed");
            ffmpeg.av_channel_layout_uninit(&outL);

            _pkt = ffmpeg.av_packet_alloc();
            _frame = ffmpeg.av_frame_alloc();

            _start = startSeconds;
            if (startSeconds > 0.05) DoSeek(startSeconds); // before thread starts → safe on this thread

            _thread = new Thread(DecodeLoop) { IsBackground = true, Name = "nexora-ffmpeg-decode", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
        }
        catch { FreeNative(); TryDeleteTemp(); throw; }
    }

    private void TryDeleteTemp()
    {
        var t = _tempFile; if (t is null) return; _tempFile = null;
        try { File.Delete(t); } catch { }
    }

    // ---- decode producer thread ----
    private void DecodeLoop()
    {
        try
        {
            while (!_stop)
            {
                double seekTarget = 0;
                bool doSeek = false;
                lock (_rbLock)
                {
                    if (_seekReq) { _seekReq = false; seekTarget = _seekVal; doSeek = true; }
                }
                if (doSeek) { DoSeek(seekTarget); continue; }

                int got = DecodeOneFrame();
                if (got == 0) continue; // no output this packet yet
                if (got < 0)
                {
                    // Stay alive while waiting for either Stop() or a new Seek() so Seek-after-EOF never deadlocks.
                    lock (_rbLock)
                    {
                        _rbEof = true;
                        Monitor.PulseAll(_rbLock);
                        while (!_stop && !_seekReq) Monitor.Wait(_rbLock);
                        if (_stop) break;
                        _rbEof = false;
                    }
                    continue;
                }
                WriteRing(_outBuf, got);
                if (_stop) break;
            }
        }
        catch
        {
            lock (_rbLock) { _rbEof = true; Monitor.PulseAll(_rbLock); }
        }
    }

    // returns: bytes written to _outBuf (>0), 0 (need more input), -1 (EOF)
    private int DecodeOneFrame()
    {
        // 1) Drain any buffered resampler output left from a previous large frame.
        if (_swrDraining)
        {
            int fl = ResampleFlush();
            if (fl > 0) return fl;
            _swrDraining = false;
        }

        // 2) Try pulling another frame already buffered in the decoder before reading more packets.
        if (ffmpeg.avcodec_receive_frame(_ctx, _frame) >= 0)
            return Resample();

        // 3) Read packets until a frame is produced or input hits EOF.
        while (!_stop && !_draining)
        {
            lock (_rbLock) { if (_seekReq) return 0; }
            int r = ffmpeg.av_read_frame(_fmt, _pkt);
            if (r < 0) { _draining = true; ffmpeg.avcodec_send_packet(_ctx, null); break; } // input EOF → drain decoder
            if (_pkt->stream_index == _audioIdx)
            {
                int sr = ffmpeg.avcodec_send_packet(_ctx, _pkt);
                ffmpeg.av_packet_unref(_pkt);
                if (sr >= 0 && ffmpeg.avcodec_receive_frame(_ctx, _frame) >= 0)
                    return Resample();
            }
            else
            {
                ffmpeg.av_packet_unref(_pkt);
            }
        }

        // 4) Drain remaining decoder frames after EOF, then flush resampler delay buffer.
        if (_draining)
        {
            if (ffmpeg.avcodec_receive_frame(_ctx, _frame) >= 0)
                return Resample();
            int fl = ResampleFlush();
            if (fl > 0) return fl;
        }
        return -1;
    }

    private int Resample()
    {
        int inCount = _frame->nb_samples;
        if (inCount <= 0) { ffmpeg.av_frame_unref(_frame); return 0; }
        int cap = _outBuf.Length / (Chan * 4);
        int got;
        fixed (byte* ob = _outBuf)
        {
            byte* outp = ob;
            byte** outpp = &outp;
            byte** inpp = (byte**)&_frame->data;
            got = ffmpeg.swr_convert(_swr, outpp, cap, inpp, inCount);
        }
        ffmpeg.av_frame_unref(_frame);
        if (got >= cap) _swrDraining = true;
        return got < 0 ? 0 : got * Chan * 4;   // float bytes
    }

    private int ResampleFlush()
    {
        if (_swr is null) return 0;
        int cap = _outBuf.Length / (Chan * 4);
        int got;
        fixed (byte* ob = _outBuf)
        {
            byte* outp = ob;
            byte** outpp = &outp;
            got = ffmpeg.swr_convert(_swr, outpp, cap, null, 0);
        }
        if (got >= cap) _swrDraining = true;
        return got <= 0 ? 0 : got * Chan * 4;
    }

    private void WriteRing(byte[] src, int len)
    {
        int pos = 0;
        while (pos < len && !_stop)
        {
            lock (_rbLock)
            {
                while (_rbLen == _rb.Length && !_stop && !_seekReq) Monitor.Wait(_rbLock);
                if (_stop || _seekReq) return; // drop remainder on seek/stop
                int space = _rb.Length - _rbLen;
                int n = Math.Min(len - pos, Math.Min(space, _rb.Length - _rbHead));
                Buffer.BlockCopy(src, pos, _rb, _rbHead, n);
                _rbHead = (_rbHead + n) % _rb.Length; _rbLen += n; pos += n;
                Monitor.PulseAll(_rbLock);
            }
        }
    }

    // ---- consumer (audio thread) ----
    public override int Read(byte[] buffer, int offset, int count)
    {
        int total = 0;
        lock (_rbLock)
        {
            while (count > 0)
            {
                while (_rbLen == 0 && !_rbEof && !_stop) Monitor.Wait(_rbLock);
                if (_rbLen == 0) break; // eof or stop
                int n = Math.Min(count, Math.Min(_rbLen, _rb.Length - _rbTail));
                Buffer.BlockCopy(_rb, _rbTail, buffer, offset, n);
                _rbTail = (_rbTail + n) % _rb.Length; _rbLen -= n;
                offset += n; count -= n; total += n;
                Interlocked.Add(ref _bytesOut, n);
                Monitor.PulseAll(_rbLock);
            }
        }
        return total; // 0 → EOF (WasapiOut stops → OnStopped advances)
    }

    private void DoSeek(double seconds)
    {
        if (_durationSec > 0) seconds = Math.Clamp(seconds, 0, _durationSec);
        long ts = (long)(seconds * ffmpeg.AV_TIME_BASE);
        int rc = ffmpeg.avformat_seek_file(_fmt, -1, long.MinValue, ts, long.MaxValue, 0);
        if (rc < 0) rc = ffmpeg.av_seek_frame(_fmt, -1, ts, ffmpeg.AVSEEK_FLAG_BACKWARD);
        if (rc < 0) AppLog.Log($"FfmpegNative.DoSeek({seconds:F2}) failed: rc={rc}");
        ffmpeg.avcodec_flush_buffers(_ctx);
        // Reset resampler internal delay buffer so stale samples from before seek don't bleed in.
        if (_swr is not null) { while (ResampleFlush() > 0) { } }
        _draining = false;
        _swrDraining = false;
        Interlocked.Exchange(ref _bytesOut, 0);
        _start = seconds;
    }

    /// In-place seek: drop buffered audio + reposition on the decode thread.
    public void Seek(double seconds)
    {
        if (_durationSec > 0) seconds = Math.Clamp(seconds, 0, _durationSec);
        else seconds = Math.Max(0, seconds);
        lock (_rbLock)
        {
            _seekVal = seconds; _seekReq = true;
            _rbHead = _rbTail = _rbLen = 0; _rbEof = false;
            Monitor.PulseAll(_rbLock);
        }
    }

    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position { get => (long)(PlaySeconds * BytesPerSec); set => throw new NotSupportedException(); }
    public override void Flush() { }
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    private void FreeNative()
    {
        SwrContext* s = _swr; if (s is not null) ffmpeg.swr_free(&s); _swr = null;
        AVFrame* f = _frame; if (f is not null) ffmpeg.av_frame_free(&f); _frame = null;
        AVPacket* p = _pkt; if (p is not null) ffmpeg.av_packet_free(&p); _pkt = null;
        AVCodecContext* c = _ctx; if (c is not null) ffmpeg.avcodec_free_context(&c); _ctx = null;
        AVFormatContext* fm = _fmt; if (fm is not null) ffmpeg.avformat_close_input(&fm); _fmt = null;
    }

    protected override void Dispose(bool disposing)
    {
        _stop = true;
        lock (_rbLock) Monitor.PulseAll(_rbLock);
        try { _thread?.Join(2000); } catch { }
        _thread = null;
        FreeNative();
        TryDeleteTemp();
        base.Dispose(disposing);
    }
}

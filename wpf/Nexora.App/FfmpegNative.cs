using System;
using System.IO;
using System.Net.Http;
using System.Runtime.InteropServices;
using System.Threading;
using FFmpeg.AutoGen;
using NAudio.Wave;

namespace Nexora.App;

/// In-process FFmpeg decoder (FFmpeg.AutoGen + bundled shared DLLs) → PCM s16le/44100/stereo feeding the
/// NAudio chain. Runs as ONE process (no ffmpeg.exe helper).
///
/// The stream is downloaded fully via .NET HttpClient (TLS handled by .NET), then fed to ffmpeg through a
/// custom AVIO context over that in-memory byte[]. So ffmpeg only demuxes/decodes — it needs NO http/https/tls
/// protocol, which lets the shipped ffmpeg be a tiny minimal build (mov/aac/mp3 only) → ~100MB less RAM.
/// A dedicated decode thread fills a ring buffer so the WASAPI render thread never blocks on decode.
public sealed unsafe class FfmpegNative : Stream
{
    private AVFormatContext* _fmt;
    private AVCodecContext* _ctx;
    private SwrContext* _swr;
    private AVPacket* _pkt;
    private AVFrame* _frame;
    private int _audioIdx = -1;
    private string? _tempFile;

    private const int Rate = 44100, Chan = 2, Bits = 16;
    private const string ChromeUA = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/140.0.0.0 Safari/537.36";
    private static readonly long BytesPerSec = (long)Rate * Chan * (Bits / 8);
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(120) };

    private readonly byte[] _outBuf = new byte[16384 * Chan * 2];

    private readonly object _rbLock = new();
    private readonly byte[] _rb = new byte[2 * 1024 * 1024]; // ~11.6 s
    private int _rbHead, _rbTail, _rbLen;
    private bool _rbEof;

    private volatile bool _stop;
    private volatile bool _seekReq;
    private double _seekVal;
    private double _start;
    private long _bytesOut;
    private double _durationSec;
    private Thread? _thread;

    public double Duration => _durationSec;
    public double PlaySeconds => _start + Interlocked.Read(ref _bytesOut) / (double)BytesPerSec;
    public WaveStream Reader => new RawSourceWaveStream(this, new WaveFormat(Rate, Bits, Chan));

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
    private static bool _dllDirSet;
    private static void EnsureDllSearchPath()
    {
        if (_dllDirSet) return;
        try { SetDllDirectory(BinDir); } catch { }
        _dllDirSet = true;
    }

    public FfmpegNative(string url, double startSeconds = 0)
    {
        EnsureDllSearchPath();
        ffmpeg.RootPath = BinDir;
        ffmpeg.av_log_set_level(ffmpeg.AV_LOG_ERROR);

        // Download the whole stream via .NET HttpClient (TLS handled by .NET), write to a temp file, and open
        // ffmpeg from the FILE path. So ffmpeg only needs the `file` protocol + mov/aac/mp3 — NO http/https/tls
        // → the shipped ffmpeg can be a tiny minimal build (~100MB less RAM).
        _tempFile = Path.Combine(Path.GetTempPath(), "nexora_" + Guid.NewGuid().ToString("N") + ".m4a");
        var bytes = DownloadBytes(url) ?? throw new InvalidOperationException("stream download failed");
        try { File.WriteAllBytes(_tempFile, bytes); }
        catch { TryDeleteTemp(); throw new InvalidOperationException("temp write failed"); }

        AVFormatContext* fmt = null;
        AVDictionary* opts = null;
        int rc = ffmpeg.avformat_open_input(&fmt, _tempFile, null, &opts);
        ffmpeg.av_dict_free(&opts);
        if (rc < 0) { TryDeleteTemp(); throw new InvalidOperationException("avformat_open_input failed: " + rc); }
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
            int srcRate = _ctx->sample_rate > 0 ? _ctx->sample_rate : Rate;
            SwrContext* swr = null;
            if (ffmpeg.swr_alloc_set_opts2(&swr, &outL, AVSampleFormat.AV_SAMPLE_FMT_S16, Rate,
                    &_ctx->ch_layout, _ctx->sample_fmt, srcRate, 0, null) < 0 || swr is null)
            { ffmpeg.av_channel_layout_uninit(&outL); throw new InvalidOperationException("swr_alloc_set_opts2 failed"); }
            _swr = swr;
            if (ffmpeg.swr_init(_swr) < 0) throw new InvalidOperationException("swr_init failed");
            ffmpeg.av_channel_layout_uninit(&outL);

            _pkt = ffmpeg.av_packet_alloc();
            _frame = ffmpeg.av_frame_alloc();

            _start = startSeconds;
            if (startSeconds > 0.05) DoSeek(startSeconds);

            _thread = new Thread(DecodeLoop) { IsBackground = true, Name = "nexora-ffmpeg-decode", Priority = ThreadPriority.AboveNormal };
            _thread.Start();
        }
        catch { FreeNative(); throw; }
    }

    private static byte[]? DownloadBytes(string url)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Get, url);
            req.Headers.TryAddWithoutValidation("User-Agent", ChromeUA);
            req.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(0, null);
            using var resp = Http.SendAsync(req).GetAwaiter().GetResult();
            if (!resp.IsSuccessStatusCode) return null;
            var b = resp.Content.ReadAsByteArrayAsync().GetAwaiter().GetResult();
            return b.Length > 1024 ? b : null;
        }
        catch { return null; }
    }

    // ---- decode producer thread ----
    private void DecodeLoop()
    {
        try
        {
            while (!_stop)
            {
                if (_seekReq) { _seekReq = false; DoSeek(_seekVal); }
                int got = DecodeOneFrame();
                if (got == 0) continue;
                if (got < 0) { lock (_rbLock) { _rbEof = true; Monitor.PulseAll(_rbLock); } break; }
                WriteRing(_outBuf, got);
                if (_stop) break;
            }
        }
        catch { lock (_rbLock) { _rbEof = true; Monitor.PulseAll(_rbLock); } }
    }

    private int DecodeOneFrame()
    {
        while (!_stop)
        {
            int r = ffmpeg.av_read_frame(_fmt, _pkt);
            if (r < 0) break;
            if (_pkt->stream_index == _audioIdx && ffmpeg.avcodec_send_packet(_ctx, _pkt) >= 0)
            {
                if (ffmpeg.avcodec_receive_frame(_ctx, _frame) >= 0)
                { ffmpeg.av_packet_unref(_pkt); return Resample(); }
            }
            ffmpeg.av_packet_unref(_pkt);
        }
        if (ffmpeg.avcodec_send_packet(_ctx, null) >= 0 && ffmpeg.avcodec_receive_frame(_ctx, _frame) >= 0)
            return Resample();
        return -1;
    }

    private int Resample()
    {
        int inCount = _frame->nb_samples;
        if (inCount <= 0) { ffmpeg.av_frame_unref(_frame); return 0; }
        int cap = _outBuf.Length / (Chan * 2);
        int got;
        fixed (byte* ob = _outBuf)
        {
            byte* outp = ob;
            byte** outpp = &outp;
            byte** inpp = (byte**)&_frame->data;
            got = ffmpeg.swr_convert(_swr, outpp, cap, inpp, inCount);
        }
        ffmpeg.av_frame_unref(_frame);
        return got < 0 ? 0 : got * Chan * 2;
    }

    private void WriteRing(byte[] src, int len)
    {
        int pos = 0;
        while (pos < len && !_stop)
        {
            lock (_rbLock)
            {
                while (_rbLen == _rb.Length && !_stop && !_seekReq) Monitor.Wait(_rbLock);
                if (_stop || _seekReq) return;
                int space = _rb.Length - _rbLen;
                int n = Math.Min(len - pos, Math.Min(space, _rb.Length - _rbHead));
                Buffer.BlockCopy(src, pos, _rb, _rbHead, n);
                _rbHead = (_rbHead + n) % _rb.Length; _rbLen += n; pos += n;
                Monitor.PulseAll(_rbLock);
            }
        }
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        int total = 0;
        lock (_rbLock)
        {
            while (count > 0)
            {
                while (_rbLen == 0 && !_rbEof && !_stop) Monitor.Wait(_rbLock);
                if (_rbLen == 0) break;
                int n = Math.Min(count, Math.Min(_rbLen, _rb.Length - _rbTail));
                Buffer.BlockCopy(_rb, _rbTail, buffer, offset, n);
                _rbTail = (_rbTail + n) % _rb.Length; _rbLen -= n;
                offset += n; count -= n; total += n;
                Interlocked.Add(ref _bytesOut, n);
                Monitor.PulseAll(_rbLock);
            }
        }
        return total;
    }

    private void DoSeek(double seconds)
    {
        long ts = (long)(seconds * ffmpeg.AV_TIME_BASE);
        ffmpeg.avformat_seek_file(_fmt, -1, long.MinValue, ts, long.MaxValue, 0);
        ffmpeg.avcodec_flush_buffers(_ctx);
        Interlocked.Exchange(ref _bytesOut, 0);
        _start = seconds;
    }

    public void Seek(double seconds)
    {
        lock (_rbLock)
        {
            _seekVal = Math.Max(0, seconds); _seekReq = true;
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

    private void TryDeleteTemp() { try { if (_tempFile is not null && File.Exists(_tempFile)) File.Delete(_tempFile); } catch { } _tempFile = null; }

    private void FreeNative()
    {
        SwrContext* s = _swr; if (s is not null) ffmpeg.swr_free(&s); _swr = null;
        AVFrame* f = _frame; if (f is not null) ffmpeg.av_frame_free(&f); _frame = null;
        AVPacket* p = _pkt; if (p is not null) ffmpeg.av_packet_free(&p); _pkt = null;
        AVCodecContext* c = _ctx; if (c is not null) ffmpeg.avcodec_free_context(&c); _ctx = null;
        AVFormatContext* fm = _fmt; if (fm is not null) ffmpeg.avformat_close_input(&fm); _fmt = null;
        TryDeleteTemp();
    }

    protected override void Dispose(bool disposing)
    {
        _stop = true;
        lock (_rbLock) Monitor.PulseAll(_rbLock);
        try { _thread?.Join(2000); } catch { }
        _thread = null;
        FreeNative();
        base.Dispose(disposing);
    }
}

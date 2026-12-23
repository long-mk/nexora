using System;
using NAudio.Wave;

namespace Nexora.App;

/// A 10-band graphic equaliser as an NAudio ISampleProvider — constant-Q peaking biquads
/// computed from the RBJ audio-EQ cookbook (the same DSP Aeri's rodio chain performs;
/// re-implemented, not copied). Gains are dB (-12..+12). Re-setting a gain keeps filter
/// state (no clicks) and is thread-safe against the playback thread.
public sealed class TenBandEqSampleProvider : ISampleProvider, IDisposable
{
    public static readonly double[] Bands = { 31, 62.5, 125, 250, 500, 1000, 2000, 4000, 8000, 16000 };
    private const double Q = 1.1;

    private sealed class Biquad
    {
        double _b0, _b1, _b2, _a1, _a2, _x1, _x2, _y1, _y2;
        public void SetPeaking(double fs, double f0, double q, double db)
        {
            double A = Math.Pow(10.0, db / 40.0);
            double w0 = 2 * Math.PI * f0 / fs;
            double cw = Math.Cos(w0), sw = Math.Sin(w0);
            double alpha = sw / (2.0 * q);
            double a0 = 1.0 + alpha / A;
            _b0 = (1.0 + alpha * A) / a0;
            _b1 = (-2.0 * cw) / a0;
            _b2 = (1.0 - alpha * A) / a0;
            _a1 = (-2.0 * cw) / a0;
            _a2 = (1.0 - alpha / A) / a0;
        }
        public float Transform(float x)
        {
            double xx = x;
            double y = _b0 * xx + _b1 * _x1 + _b2 * _x2 - _a1 * _y1 - _a2 * _y2;
            _x2 = _x1; _x1 = xx; _y2 = _y1; _y1 = y;
            return (float)y;
        }
    }

    private readonly ISampleProvider _source;
    private readonly int _channels;
    private readonly float _sr;
    private readonly Biquad[] _f;
    private readonly object _gate = new();
    private readonly double[] _gains = new double[Bands.Length];
    private readonly float[] _buf;

    public TenBandEqSampleProvider(ISampleProvider source)
    {
        _source = source;
        _channels = source.WaveFormat.Channels;
        _sr = source.WaveFormat.SampleRate;
        _f = new Biquad[Bands.Length];
        _buf = new float[4096];
        for (int i = 0; i < Bands.Length; i++)
        {
            _f[i] = new Biquad();
            _f[i].SetPeaking(_sr, Bands[i], Q, 0);
            _gains[i] = 0;
        }
    }

    public WaveFormat WaveFormat => _source.WaveFormat;

    public double[] Gains { get { lock (_gate) return (double[])_gains.Clone(); } }

    public void SetGain(int band, double db)
    {
        lock (_gate)
        {
            if (band < 0 || band >= Bands.Length) return;
            db = Math.Clamp(db, -12, 12);
            if (Math.Abs(_gains[band] - db) < 0.005) return;
            _gains[band] = db;
            _f[band].SetPeaking(_sr, Bands[band], Q, db);
        }
    }

    public void Reset()
    {
        lock (_gate)
            for (int i = 0; i < Bands.Length; i++) { _gains[i] = 0; _f[i].SetPeaking(_sr, Bands[i], Q, 0); }
    }

    public int Read(float[] buffer, int offset, int count)
    {
        int read = _source.Read(buffer, offset, count);
        if (read <= 0) return read;
        lock (_gate)
        {
            for (int baseIdx = 0; baseIdx < read; baseIdx += _buf.Length)
            {
                int len = Math.Min(_buf.Length, read - baseIdx);
                for (int i = 0; i < len; i++) _buf[i] = buffer[offset + baseIdx + i];
                for (int b = 0; b < _f.Length; b++)
                    for (int i = 0; i < len; i++)
                        _buf[i] = _f[b].Transform(_buf[i]);
                for (int i = 0; i < len; i++) buffer[offset + baseIdx + i] = _buf[i];
            }
        }
        return read;
    }

    public void Dispose() { /* owns no unmanaged resources; source disposed by the player */ }
}

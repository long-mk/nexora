using System;
using NAudio.Wave;

namespace Nexora.App;

/// One-pass loudness normaliser: tracks smoothed RMS and nudges gain toward a target,
/// with a hard clamp to avoid clipping. Approximate (not 2-pass ReplayGain) — good enough
/// to stop quiet tracks being drowned by loud ones. Can be toggled live (checked per read).
public sealed class LoudnessNormalizeSampleProvider : ISampleProvider
{
    private readonly ISampleProvider _src;
    private double _rms = 0.1;
    private double _gain = 1.0;
    private readonly double _smoothRms, _smoothGain;

    public bool Enabled { get; set; }
    public static readonly double Target = 0.13; // ~ -17.7 dBFS

    public LoudnessNormalizeSampleProvider(ISampleProvider src)
    {
        _src = src;
        double sr = Math.Max(1, src.WaveFormat.SampleRate);
        _smoothRms = 0.25 / (0.25 + 0.05 * sr / 1000.0);   // ~50 ms attack toward new RMS
        _smoothGain = 0.05;                                  // slow gain move (avoids pumping)
    }

    public WaveFormat WaveFormat => _src.WaveFormat;

    public int Read(float[] buffer, int offset, int count)
    {
        int read = _src.Read(buffer, offset, count);
        if (read <= 0) return read;
        if (!Enabled) { _gain += (1.0 - _gain) * _smoothGain; return read; }

        double sum = 0;
        for (int i = 0; i < read; i++) { double v = buffer[offset + i]; sum += v * v; }
        double inst = Math.Sqrt(sum / read);
        _rms += (inst - _rms) * _smoothRms;
        double g = _rms > 1e-4 ? Math.Clamp(Target / _rms, 0.25, 4.0) : 1.0;
        _gain += (g - _gain) * _smoothGain;
        for (int i = 0; i < read; i++)
        {
            double v = buffer[offset + i] * _gain;
            buffer[offset + i] = (float)(v > 1 ? 1 : v < -1 ? -1 : v);
        }
        return read;
    }
}

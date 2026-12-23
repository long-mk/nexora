using System;
using NAudio.Wave;

namespace Nexora.App;

/// Pass-through provider that copies a mono mix-down of recent samples into a ring buffer,
/// so the UI can render a spectrum without touching the audio path's timing.
public sealed class TapSampleProvider : ISampleProvider
{
    private readonly ISampleProvider _src;
    private readonly int _ch;
    private readonly object _g = new();
    private readonly float[] _ring;
    private int _head, _filled;

    public TapSampleProvider(ISampleProvider src, int capacity = 4096)
    {
        _src = src;
        _ch = Math.Max(1, src.WaveFormat.Channels);
        _ring = new float[capacity];
    }

    public WaveFormat WaveFormat => _src.WaveFormat;

    public int Read(float[] buffer, int offset, int count)
    {
        int read = _src.Read(buffer, offset, count);
        if (read > 0)
        {
            lock (_g)
            {
                int frames = read / _ch;
                for (int i = 0; i < frames; i++)
                {
                    float m = 0;
                    for (int k = 0; k < _ch; k++) m += buffer[offset + i * _ch + k];
                    _ring[_head] = m / _ch;
                    _head = (_head + 1) % _ring.Length;
                    if (_filled < _ring.Length) _filled++;
                }
            }
        }
        return read;
    }

    /// Most recent `count` mono samples, oldest→newest.
    public float[] Snapshot(int count)
    {
        lock (_g)
        {
            int n = Math.Min(count, _filled);
            var a = new float[n];
            for (int i = 0; i < n; i++) a[i] = _ring[(_head - n + i + _ring.Length * 2) % _ring.Length];
            return a;
        }
    }
}

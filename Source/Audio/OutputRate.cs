using System;
using System.Numerics;
using System.Runtime.CompilerServices;

namespace PaxTrack;

/// <summary>
/// One rational sample clock for the complete bus. Never rematrixes channels.
/// Native 48 kHz is bit transparent for finite samples within full scale.
/// </summary>
internal sealed class OutputRate
{
    private const int Taps = 96;
    private const double Delay = (Taps + 1) / 2d;
    private readonly int channels, rate, phases;
    private readonly RenderAudio render;
    private readonly float[] samples, kernel;
    private int remainder;

    internal OutputRate(RenderAudio render, int rate, int channels, int capacity)
    {
        this.render = render;
        this.channels = channels;
        this.rate = rate;
        if (rate == Clock.Rate)
        {
            samples = kernel = [];
            return;
        }
        if (rate is < 32_000 or > 192_000)
            throw new ArgumentOutOfRangeException(nameof(rate));
        int divisor = rate, other = Clock.Rate;
        while (other != 0) (divisor, other) = (other, divisor % other);
        phases = Math.Min(2048, rate / divisor);
        int maxInput = checked((int)(((long)capacity * Clock.Rate + rate - 1) / rate));
        samples = new float[checked((Taps + maxInput) * channels)];
        kernel = BuildKernel(phases, 0.93 * Math.Min(1, (double)rate / Clock.Rate));
    }

    internal double DelayMs => rate == Clock.Rate ? 0 : 1_000 * Delay / Clock.Rate;

    internal void Reset()
    {
        remainder = 0;
        Array.Clear(samples);
    }

    internal void Fill(Span<float> packet)
    {
        if (rate == Clock.Rate)
        {
            Read(packet);
            return;
        }

        int input = (int)((remainder + (long)(packet.Length / channels) * Clock.Rate) / rate);
        int history = Taps * channels;
        if (input > 0) Read(samples.AsSpan(history, input * channels));
        // The newest tap ends before floor(source time). The converter never
        // asks the transport to play ahead. All channels share this same phase.
        int left = 0, phase = remainder;
        for (int dst = 0; dst < packet.Length; dst += channels)
        {
            int row = (phase * phases + rate / 2) / rate;
            Apply(samples, left, kernel, row * Taps, packet.Slice(dst, channels));
            phase += Clock.Rate;
            left += (phase / rate) * channels;
            phase %= rate;
        }
        remainder = phase;
        samples.AsSpan(input * channels, history).CopyTo(samples);
        Protect(packet);
    }

    private void Read(Span<float> destination)
    {
        destination.Clear();
        render(destination, channels);
        Protect(destination);
    }

    private static void Protect(Span<float> data)
    {
        foreach (ref float value in data)
        {
            if (!float.IsFinite(value)) value = 0;
            else if (value > 1) value = 1;
            else if (value < -1) value = -1;
        }
    }

    [MethodImpl(MethodImplOptions.AggressiveOptimization)]
    private static void Apply(float[] source, int first, float[] table, int offset, Span<float> frame)
    {
        int channels = frame.Length;
        int ch = 0;
        if (Vector.IsHardwareAccelerated)
        {
            for (; ch + Vector<float>.Count <= channels; ch += Vector<float>.Count)
            {
                var sum = Vector<float>.Zero;
                for (int tap = 0, i = first + ch; tap < Taps; tap++, i += channels)
                    sum += new Vector<float>(source, i) * table[offset + tap];
                sum.CopyTo(frame[ch..]);
            }
        }
        for (; ch < channels; ch++)
        {
            float sum = 0;
            for (int tap = 0, i = first + ch; tap < Taps; tap++, i += channels)
                sum += source[i] * table[offset + tap];
            frame[ch] = sum;
        }
    }

    private static float[] BuildKernel(int phases, double cutoff)
    {
        // A four-term Blackman-Harris window with per-phase DC normalization.
        // Common rates have exact phases. Cap the table for uncommon rates.
        var result = new float[(phases + 1) * Taps];
        for (int p = 0; p <= phases; p++)
        {
            double sum = 0;
            for (int i = 0; i < Taps; i++)
            {
                double t = i - (Taps - 1) / 2d - (double)p / phases;
                double theta = 2 * Math.PI * t / Taps;
                double window = 0.35875 + 0.48829 * Math.Cos(theta)
                    + 0.14128 * Math.Cos(2 * theta) + 0.01168 * Math.Cos(3 * theta);
                double sinc = Math.Abs(t) < 1e-10 ? cutoff : Math.Sin(Math.PI * t * cutoff) / (Math.PI * t);
                double coefficient = window * sinc;
                result[p * Taps + i] = (float)coefficient;
                sum += coefficient;
            }
            for (int i = 0; i < Taps; i++) result[p * Taps + i] /= (float)sum;
        }
        return result;
    }
}

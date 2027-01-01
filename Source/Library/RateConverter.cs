using System;
using System.Collections.Generic;
using System.IO;
using System.Numerics;

namespace PaxTrack;

// One time base for both channels. Input samples are streamed so high-rate WAVs
// do not require a second, native-rate copy of the entire file in memory.
internal sealed class RateConverter
{
    const int Block = 16_384;
    const int OutputChunk = 480_000;
    readonly int rate, channels, maxFrames, radius, phases;
    readonly float[] left = [], right = [];
    readonly float[][] coefficients = [];
    readonly List<float[]> chunks = [];
    readonly bool knownLength;
    float[] cursor;
    int inputFrames, outputFrames, buffered, written;

    public RateConverter(int rate, int channels, long? length = null)
    {
        if (channels is not (1 or 2))
            throw new InvalidDataException("Use a mono or stereo stem. Split surround audio before importing.");
        if (rate is < 8_000 or > 192_000)
            throw new InvalidDataException("Use a sample rate between 8 and 192 kHz.");
        this.rate = rate;
        this.channels = channels;
        maxFrames = rate * SetRules.MaxSeconds;
        if (length is <= 0 || length > maxFrames)
            throw new InvalidDataException("Stems must contain audio and be no more than 30 minutes long.");
        knownLength = length.HasValue;
        cursor = knownLength
            ? new float[OutputLength((int)length!.Value) * channels]
            : new float[OutputChunk];
        if (rate == Clock.Rate) return;

        // A symmetric windowed sinc low-pass before decimation. Use a rational
        // phase bank for common rates, a bounded bank for unusual rates.
        double ratio = Math.Min(1, (double)Clock.Rate / rate);
        radius = (int)Math.Ceiling(40 / ratio / 8) * 8;
        int a = Clock.Rate, b = rate;
        while (b != 0) (a, b) = (b, a % b);
        phases = Math.Min(2048, Clock.Rate / a);
        coefficients = new float[phases + 1][];
        for (int p = 0; p <= phases; p++)
        {
            double norm = 0;
            float[] kernel = coefficients[p] = new float[2 * radius];
            for (int k = 0; k < kernel.Length; k++)
            {
                double x = k + 1 - radius - (double)p / phases;
                double cutoff = ratio * .953;
                double sinc = Math.Abs(x) < 1e-12 ? cutoff : Math.Sin(Math.PI * x * cutoff) / (Math.PI * x);
                double w = Math.PI * x / radius;
                double window = .42 + .5 * Math.Cos(w) + .08 * Math.Cos(2 * w);
                norm += kernel[k] = (float)(sinc * window);
            }
            for (int k = 0; k < kernel.Length; k++) kernel[k] /= (float)norm;
        }
        left = new float[Block + radius * 3];
        if (channels == 2) right = new float[left.Length];
        buffered = radius; // Negative input positions are silent.
    }

    int OutputLength(int frames) =>
        Math.Max(1, (int)Math.Round((double)frames * Clock.Rate / rate));

    public void Add(ReadOnlySpan<float> source)
    {
        if (source.Length % channels != 0 || source.Length / channels > maxFrames - inputFrames)
            throw new InvalidDataException("Invalid frame boundary or stem longer than 30 minutes.");
        CanonicalWave.CheckSamples(source);
        if (rate == Clock.Rate)
        {
            inputFrames += source.Length / channels;
            outputFrames = inputFrames;
            while (!source.IsEmpty)
            {
                EnsureCapacity();
                int batch = Math.Min(cursor.Length - written, source.Length);
                source[..batch].CopyTo(cursor.AsSpan(written));
                written += batch;
                source = source[batch..];
            }
            return;
        }

        while (!source.IsEmpty)
        {
            int batch = Math.Min(Block, source.Length / channels);
            if (channels == 1) source[..batch].CopyTo(left.AsSpan(buffered));
            else
            {
                for (int i = 0; i < batch; i++)
                {
                    left[buffered + i] = source[i * 2];
                    right[buffered + i] = source[i * 2 + 1];
                }
            }
            inputFrames += batch;
            buffered += batch;
            source = source[(batch * channels)..];
            Process(false);
        }
    }

    void EnsureCapacity()
    {
        if (written < cursor.Length) return;
        if (knownLength) throw new InvalidDataException("Unexpected audio past the declared frame count.");
        chunks.Add(cursor);
        cursor = new float[OutputChunk];
        written = 0;
    }

    void Process(bool final)
    {
        int origin = inputFrames - buffered;
        int limit = OutputLength(inputFrames);
        if (final)
        {
            Array.Clear(left, buffered, radius);
            if (channels == 2) Array.Clear(right, buffered, radius);
        }
        while (outputFrames < limit)
        {
            long position = (long)outputFrames * rate;
            int center = (int)(position / Clock.Rate);
            if (!final && center + radius >= inputFrames) break;
            int offset = center + 1 - radius - origin;
            int phase = ((int)(position % Clock.Rate) * phases + Clock.Rate / 2) / Clock.Rate;
            float[] kernel = coefficients[phase];
            EnsureCapacity();
            cursor[written++] = Sum(left, offset, kernel);
            if (channels == 2) cursor[written++] = Sum(right, offset, kernel);
            outputFrames++;
        }
        int drop = buffered - radius * 2;
        if (drop <= 0 || final) return;
        buffered -= drop;
        Array.Copy(left, drop, left, 0, buffered);
        if (channels == 2) Array.Copy(right, drop, right, 0, buffered);
    }

    static float Sum(float[] signal, int offset, float[] kernel)
    {
        int i = 0;
        var sum = Vector<float>.Zero;
        for (; i <= kernel.Length - Vector<float>.Count; i += Vector<float>.Count)
            sum += new Vector<float>(signal, offset + i) * new Vector<float>(kernel, i);
        float value = Vector.Sum(sum);
        for (; i < kernel.Length; i++) value += signal[offset + i] * kernel[i];
        return value;
    }

    public Pcm Finish()
    {
        if (inputFrames < 1) throw new InvalidDataException("The file has no audio samples.");
        if (rate != Clock.Rate) Process(true);
        if (knownLength)
        {
            if (written != cursor.Length) throw new InvalidDataException("The audio file ended early.");
            return new Pcm(cursor, channels);
        }
        var result = new float[outputFrames * channels];
        int index = 0;
        foreach (float[] chunk in chunks)
        {
            chunk.CopyTo(result, index);
            index += chunk.Length;
        }
        cursor.AsSpan(0, written).CopyTo(result.AsSpan(index));
        return new Pcm(result, channels);
    }
}

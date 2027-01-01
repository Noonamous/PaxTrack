using System.Diagnostics;
using PaxTrack;

internal static partial class Program
{
    private static float[] PulseStream(int rate, int channels, int frames, bool variable)
    {
        int consumed = 0;
        var converter = new OutputRate((span, count) =>
        {
            Assert(count == channels, "changed channel count");
            for (int i = 0; i < span.Length; i += channels)
            {
                if (consumed % 193 == 0)
                {
                    span[i + channels - 1] = 0.375f;
                    if (channels > 1) span[i + channels - 2] = -0.375f;
                }
                consumed++;
            }
        }, rate, channels, 1024);
        var samples = new float[frames * channels];
        var random = new Random(4321);
        int pos = 0;
        while (pos < frames)
        {
            int block = variable ? (pos < 8 ? 1 : random.Next(1, 775)) : 1024;
            block = Math.Min(block, frames - pos);
            converter.Fill(samples.AsSpan(pos * channels, block * channels));
            pos += block;
            Assert(consumed == (long)pos * Clock.Rate / rate, "rational sample cursor drift");
        }
        return samples;
    }

    private static void ClockAndIsolation()
    {
        foreach (var (rate, channels) in new[]
        {
            (32000, 1), (44100, 2), (48000, 4), (88000, 7), (88200, 8), (96000, 10),
            (176400, 16), (192000, 32), (47999, 3)
        })
        {
            int frames = rate / 8 + 311;
            var a = PulseStream(rate, channels, frames, false);
            var b = PulseStream(rate, channels, frames, true);
            Assert(a.SequenceEqual(b), $"packet boundaries change {rate} Hz output");
            double power = 0;
            for (int i = 0; i < a.Length; i += channels)
            {
                float last = a[i + channels - 1];
                power += last * last;
                if (channels > 1) Assert(last == -a[i + channels - 2], "two channels lost sync");
                for (int j = 0; j < channels - 2; j++) Assert(a[i + j] == 0, "channel bleed");
            }
            Assert(power > 0.01, "missing pulses");
        }
    }

    // Non-musical calibration sine, generated one frequency at a time.
    private static double Gain(int rate, int frequency)
    {
        int position = 0;
        var converter = new OutputRate((span, _) =>
        {
            for (int i = 0; i < span.Length; i++)
                span[i] = (float)(0.25 * Math.Sin(2 * Math.PI * frequency * position++ / Clock.Rate));
        }, rate, 1, 1024);
        var packet = new float[1024];
        converter.Fill(packet);
        double sum = 0;
        int target = rate / 4;
        for (int offset = 0; offset < target; offset += 1024)
        {
            var block = packet.AsSpan(0, Math.Min(1024, target - offset));
            converter.Fill(block);
            foreach (float sample in block) sum += (double)sample * sample;
        }
        return 10 * Math.Log10(sum / target * 2 / (0.25 * 0.25));
    }

    private static void Filter()
    {
        foreach (int rate in new[] { 32000, 44100, 48000, 96000, 192000 })
        {
            int position = 0;
            var converter = new OutputRate((span, _) =>
            {
                for (int i = 0; i < span.Length; i += 2)
                {
                    if (position++ == 96) span[i] = 0.5f;
                    span[i + 1] = 0.125f;
                }
            }, rate, 2, 1200);
            var data = new float[2400];
            converter.Fill(data);
            int peak = Enumerable.Range(0, 1200).MaxBy(x => Math.Abs(data[x * 2]));
            double expected = (96 + converter.DelayMs * Clock.Rate / 1000) * rate / Clock.Rate;
            Assert(Math.Abs(peak - expected) <= 0.501, $"impulse alignment at {rate} Hz");
            for (int k = 800; k < 1200; k++)
                Assert(Math.Abs(data[k * 2 + 1] - 0.125f) < 1e-6, "non-unity DC gain");
            double low = Gain(rate, 1000), high = Gain(rate, 10000);
            Assert(Math.Abs(low) < 0.01 && Math.Abs(high) < 0.01, $"passband level at {rate} Hz");
        }
        double at32 = Gain(32000, 18000);
        double at44 = Gain(44100, 23500);
        Console.WriteLine($"      attenuation 18 kHz -> 32 kHz sink {at32:F1} dB, 23.5 kHz -> 44.1 kHz sink {at44:F1} dB");
        Assert(at32 < -70 && at44 < -70, "stopband attenuation");
    }

    private static void Benchmark()
    {
        foreach (var (rate, channels) in new[] { (48000, 8), (44100, 2), (96000, 8), (192000, 32) })
        {
            int count = rate / 100;
            var packet = new float[count * channels];
            var kernel = new OutputRate((data, ch) =>
            {
                for (int i = 0; i < data.Length; i += 120 * ch) data[i] = 0.125f;
            }, rate, channels, count);
            for (int i = 0; i < 25; i++) kernel.Fill(packet);
            var observations = new long[600];
            long bytes = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < observations.Length; i++)
            {
                long start = Stopwatch.GetTimestamp();
                kernel.Fill(packet);
                observations[i] = Stopwatch.GetTimestamp() - start;
            }
            bytes = GC.GetAllocatedBytesForCurrentThread() - bytes;
            Array.Sort(observations);
            double Milliseconds(int index) => observations[index] * 1_000d / Stopwatch.Frequency;
            Console.WriteLine($"      {rate,6} Hz {channels,2} ch x 600 10 ms blocks, p50 {Milliseconds(300):F3} ms," +
                              $" p99 {Milliseconds(593):F3} ms, max {Milliseconds(599):F3} ms, allocated {bytes} B");
            Assert(bytes == 0, "rate adapter allocated in steady state");
            Assert(Milliseconds(300) < 10, "median converter time exceeded real-time budget");
        }
    }
}

using System.Diagnostics;
using PaxTrack;

internal static partial class Suite
{
    private static void MidPullMute()
    {
        // A deliberately oversized callback makes the race observable without a
        // test-only hook in Mixer. Channel 2 must survive muting channel 1 exactly.
        const int stems = 32, length = 960_000;
        var lanes = Enumerable.Range(0, stems).Select(i => Mono(i == 0 ? 1 : 2)).ToArray();
        var song = Make(length, lanes);
        song.Sections.Add(new Section { Start = length / 2 });
        var signal = Constant(length, 1f / 64);
        signal[0] = 0;
        var pcm = new Pcm(signal, 1);
        var m = Ready(song, Enumerable.Repeat(pcm, stems).ToArray());
        m.SmoothSplices = false;
        m.Play();
        m.Pull(1, 2);
        m.Queue(0);
        var block = new float[(length - 1000) * 2];
        var render = Task.Factory.StartNew(() => m.Render(block, 2), TaskCreationOptions.LongRunning);
        Require(SpinWait.SpinUntil(() => m.Peak(0) > 0 || render.IsCompleted, 5000), "pull never began");
        lanes[0].Mute = true;
        m.Update(song);
        render.GetAwaiter().GetResult();
        Require(m.RebuiltBlocks == 1 && m.InterruptedBlocks == 0, "failed to recalculate a revoked block");
        Require(m.StepIndex == 0 && m.Queued == -1 && m.Position == length / 2 - 999, "replay changed clock or queue");
        for (int i = 0; i < block.Length / 2; ++i)
        {
            float expected = i == length / 2 - 1 ? 0 : (stems - 1) / 64f;
            if (block[2 * i] != 0 || block[2 * i + 1] != expected)
                throw new InvalidOperationException($"Mute interrupted a different channel at frame {i}");
        }
    }

    private static void Race()
    {
        var song = Make(65536, Mono(1));
        song.Sections.Add(new Section { Start = 32768 });
        var pcm = new Pcm(Constant(65536, 0.125f), 1);
        var m = Ready(song, pcm);
        m.Loop = true;
        m.Play();
        int mode = 1; // > 0 means audible, < 0 means muted, zero while editing.
        int quietReads = 0, calls = 0, stop = 0;
        using var started = new ManualResetEventSlim();
        var consumer = Task.Factory.StartNew(() =>
        {
            var scratch = new float[256];
            started.Set();
            while (Volatile.Read(ref stop) == 0)
            {
                int before = Volatile.Read(ref mode);
                m.Render(scratch, 2);
                int after = Volatile.Read(ref mode);
                if (before < 0 && after == before)
                {
                    Silent(scratch, "published mute");
                    Interlocked.Increment(ref quietReads);
                }
                for (int i = 0; i < scratch.Length; i += 2)
                    if (!float.IsFinite(scratch[i]) || scratch[i] < 0 || scratch[i] > 0.125f || scratch[i + 1] != 0)
                        throw new InvalidOperationException("Concurrent route corruption");
                Interlocked.Increment(ref calls);
            }
        }, TaskCreationOptions.LongRunning);
        try
        {
            Require(started.Wait(TimeSpan.FromSeconds(5)), "callback failed to start");
            for (int i = 1; i <= 4000; ++i)
            {
                Volatile.Write(ref mode, 0);
                song.Stems[0].Mute = (i & 1) == 0;
                song.Stems[0].Db = -(i % 12);
                m.Update(song);
                if (i % 7 == 0) m.Seek(i * 37 % 65536);
                if (i % 11 == 0) m.Queue(i % 2);
                if (i % 13 == 0) m.Jump(i % 2);
                if (i % 53 == 0) m.SetRange(900, 2400);
                if (i % 59 == 0) m.ClearRange();
                if (i % 67 == 0) { m.Pause(); m.Play(); }
                if (i % 139 == 0)
                {
                    m.Load(song, [pcm]);
                    m.Loop = true;
                    m.Play();
                }
                Volatile.Write(ref mode, song.Stems[0].Mute ? -i : i);
                Require(m.Position is >= 0 and <= 65536 && m.Pass is >= 1 and <= 32, "torn transport");
                _ = m.MasterPeak;
                _ = m.Peak(0);
                Thread.SpinWait(200);
            }
            Require(SpinWait.SpinUntil(() => Volatile.Read(ref quietReads) >= 20 || consumer.IsCompleted, 1000),
                "not enough muted blocks");
        }
        finally
        {
            Volatile.Write(ref stop, 1);
            consumer.GetAwaiter().GetResult();
        }
        Require(quietReads >= 20 && calls > quietReads && m.ConcurrentCallbacks == 0, "concurrency coverage");
        Console.WriteLine($"      {calls:N0} pulls, {quietReads:N0} stable mute blocks silent, " +
            $"{m.RebuiltBlocks:N0} rebuilt, {m.InterruptedBlocks:N0} suppressed during competing edits");
    }

    private static void Benchmark(int seconds)
    {
        const int stemCount = 24, lanes = 16, frames = 512, length = 96000;
        var song = Make(length);
        song.MasterDb = -12;
        song.Click = true;
        song.ClickOutput = lanes;
        song.Bpm = 120;
        song.Sections.AddRange([new Section { Start = 24000 }, new Section { Start = 72000 }]);
        var audio = new List<Pcm>();
        for (int i = 0; i < stemCount; ++i)
        {
            int width = i % 2 + 1;
            var samples = new float[length * width];
            for (int j = 0; j < length; ++j)
            {
                samples[j * width] = (float)(0.04 * Math.Sin(Math.Tau * 1000 * j / Clock.Rate));
                if (width == 2) samples[j * width + 1] = j % 12000 == 0 ? 0.0625f : 0;
            }
            audio.Add(new Pcm(samples, width));
            song.Stems.Add(new Stem { Db = -3, Output = 1 + (i % 7) * 2, Stereo = true, Channels = width });
        }

        var mixer = Ready(song, audio.ToArray());
        mixer.SetRange(0, length);
        mixer.Play();
        var output = new float[frames * lanes];
        for (int i = 0; i < 2500; ++i) mixer.Render(output, lanes);
        mixer.Stop();
        mixer.Play();
        int blocks = seconds * Clock.Rate / frames;
        var timings = new long[blocks];
        long beforeFrames = mixer.RenderedFrames;
        long overruns = mixer.Overruns;
        long allocations = GC.GetAllocatedBytesForCurrentThread();
        long start = Stopwatch.GetTimestamp();
        for (int i = 0; i < blocks; ++i)
        {
            long t = Stopwatch.GetTimestamp();
            mixer.Render(output, lanes);
            timings[i] = Stopwatch.GetTimestamp() - t;
        }
        double elapsed = Stopwatch.GetElapsedTime(start).TotalSeconds;
        allocations = GC.GetAllocatedBytesForCurrentThread() - allocations;
        long rendered = mixer.RenderedFrames - beforeFrames;
        long budgetMisses = mixer.Overruns - overruns;
        double budget = 1000d * frames / Clock.Rate;
        double milliseconds = 1000d / Stopwatch.Frequency;
        Array.Sort(timings);
        double Quantile(double q) => timings[(int)Math.Ceiling(q * blocks) - 1] * milliseconds;
        Console.WriteLine($"      Simulated {rendered / (double)Clock.Rate:N1} s in {elapsed:F3} s " +
            $"({seconds / elapsed:F1}×), 24 stems (12 mono + 12 stereo), click, 16 outputs, 48 kHz");
        Console.WriteLine($"      {blocks:N0} pulls × {frames} frames, {budget:F3} ms nominal period, {mixer.LoopCount:N0} wraps");
        Console.WriteLine($"      Compute time in ms | p50 {Quantile(.5):F4} | p99 {Quantile(.99):F4} | " +
            $"p99.9 {Quantile(.999):F4} | max {Quantile(1):F4}");
        Console.WriteLine($"      {budgetMisses:N0} internal budget misses | {allocations:N0} bytes allocated on render thread " +
            $"| {mixer.Clipped:N0} clipped samples | {mixer.InterruptedBlocks:N0} interrupted blocks");
        Console.WriteLine("      Warm, unpaced, in-memory discard measurement. No device latency or hardware dropout claim.");
        Require(rendered == (long)blocks * frames && mixer.LoopCount == rendered / length &&
            mixer.Position == rendered % length, "soak drift");
        Require(allocations == 0, "callback allocated managed memory");
        Require(mixer.Clipped == 0 && mixer.InterruptedBlocks == 0, "unexpected clipping or suppression");
        Require(Quantile(.99) < budget, "p99 computation exceeds nominal callback budget");
    }
}

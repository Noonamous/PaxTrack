using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using PaxTrack;

internal static partial class Program
{
    private static int passed;
    private static readonly RenderAudio Silence = (packet, _) => packet.Clear();

    [STAThread]
    public static int Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        Console.WriteLine($"PaxTrack output verification | {DateTimeOffset.UtcNow:O}");
        Console.WriteLine($"{RuntimeInformation.OSDescription} | .NET {Environment.Version} | {RuntimeInformation.ProcessArchitecture}");
        Console.WriteLine("All initialized sinks are memory clients or discard. No Windows audio stream is opened.");
        try
        {
            if (args.Contains("--scan")) Check("read-only endpoint discovery, STA and MTA", Scan);
            Check("wire format validation and unsupported format rejection", WireFormats);
            Check("native float, interleaving, capacity, protective ceiling and preclear", ValidStream);
            Check("16/24/32-bit integer PCM, sign, valid-bit alignment and hard limits", IntegerStream);
            Check("speaker map, endpoint ID, name, channel and rate revalidation", StaleEndpoint);
            Check("invalid arm and duplicate stop", InvalidArm);
            Check("startup failure, runtime device loss and failed queue reset", Failures);
            Check("render exception drops packet, no fallback or auto-rearm", RenderFailure);
            Check("panic while a packet is in flight", CancelWrite);
            Check("panic while endpoint is opening", CancelStartup);
            Check("unresponsive endpoint stops without reconnection", EndpointTimeout);
            Check("slow callback and starvation telemetry", SlowRender);
            Check("revocation survives a blocked callback, prevents overlapping sessions", StuckRender);
            Check("repeatable flush, no conversion tails or queued samples across seek", Flush);
            Check("exact common clock, packet invariance and isolated channels", ClockAndIsolation);
            Check("passband fidelity, anti-aliasing, phase alignment and DC gain", Filter);
            Check("non-native device clock through mixer, seek, guide mute and loop", MixerBridge);
            Check("converter timing and steady-state allocations", Benchmark);
            if (args.Contains("--extended")) Check("24-stem mixer through discard, sustained clock", LoadedDiscard);
            Check("real-time discard clock and software panic", () => Discard(args.Contains("--extended") ? 3000 : 300));
            Check("repeated starts and disposal", Restart);
            Console.WriteLine($"PASS {passed} checks. No venue latency, hardware or audible output validated.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"FAIL after {passed} checks: {ex}");
            return 1;
        }
    }

    private static void Check(string name, Action action)
    {
        action();
        Console.WriteLine($"PASS  {name}");
        passed++;
    }

    private static void Assert(bool condition, string issue)
    {
        if (!condition) throw new InvalidOperationException(issue);
    }

    private static void Eventually(Func<bool> condition, string issue, int ms = 1600) =>
        Assert(SpinWait.SpinUntil(condition, ms), issue);

    private static void Throws<T>(Action act) where T : Exception
    {
        try { act(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}");
    }

    private static AudioHost Virtual(MemoryClient bus, RenderAudio? action = null) =>
        new(action ?? Silence, (selected, command) => WasapiSink.OpenMemory(selected, command, bus));

    private static void Scan()
    {
        var devices = AudioHost.Devices();
        var worker = Task.Run(AudioHost.Devices).GetAwaiter().GetResult();
        foreach (var list in new[] { devices, worker })
        {
            Assert(list.All(d => !string.IsNullOrWhiteSpace(d.Name) && !string.IsNullOrWhiteSpace(d.Id)
                && d.Rate is >= 32000 and <= 192000 && d.Channels is >= 1 and <= 32), "invalid supported endpoint");
            Assert(list.DistinctBy(x => x.Id).Count() == list.Count, "endpoint repeated");
        }
        Console.WriteLine($"      query counts {devices.Count}/{worker.Count}. Endpoint names and identifiers omitted.");
        foreach (var g in devices.GroupBy(x => (x.Channels, x.Rate, x.ChannelMask)))
            Console.WriteLine($"      {g.Count()} x {g.Key.Channels} ch, {g.Key.Rate} Hz, mask 0x{g.Key.ChannelMask:X8}");
    }

    private static void WireFormats()
    {
        static DeviceFormat Read(byte[] raw)
        {
            var memory = Marshal.AllocHGlobal(raw.Length);
            try
            {
                Marshal.Copy(raw, 0, memory, raw.Length);
                return DeviceFormat.Read(memory);
            }
            finally { Marshal.FreeHGlobal(memory); }
        }
        byte[] proper = MemoryClient.Wire(2, 48000, 3, 32, 32, 3);
        var format = Read(proper);
        Assert(format is { Mask: 3, Float: true, Bytes: 4, Channels: 2, Rate: 48000 }, "float format");
        byte[] basic = proper[..18];
        basic[0] = 3;
        basic[1] = 0;
        basic[16] = 0;
        Assert(Read(basic) is { Mask: 0, Float: true }, "simple WAVEFORMATEX");
        foreach (int index in new[] { 0, 2, 5, 8, 12, 14, 18, 20, 24, 39 })
        {
            var altered = (byte[])proper.Clone();
            altered[index] ^= 1;
            Throws<NotSupportedException>(() => Read(altered));
        }
        basic[0] = 0xfe;
        basic[1] = 0xff;
        Throws<NotSupportedException>(() => Read(basic));
        Throws<NotSupportedException>(() => Read(MemoryClient.Wire(2, 16000, 3, 16, 16, 1)));
        Throws<NotSupportedException>(() => Read(MemoryClient.Wire(2, 48000, 3, 24, 32, 1)));
        Throws<NotSupportedException>(() => Read(MemoryClient.Wire(33, 48000, 0, 32, 32, 3)));
    }

    private static void ValidStream()
    {
        using var bus = new MemoryClient(8, 48000, 0x63f);
        int calls = 0;
        using var host = Virtual(bus, (data, ch) =>
        {
            Assert(ch == 8, "missing channels");
            if (++calls == 1)
            {
                data[0] = 0.25f;
                data[1] = -0.5f;
                data[2] = float.NaN;
                data[3] = float.PositiveInfinity;
                data[4] = 2;
                data[5] = -2;
                data[6] = float.NegativeInfinity;
                data[^1] = 0.125f;
            }
        });
        Assert(!host.Armed && !host.Running && host.Fault == null && bus.OpenCount == 0, "initial state");
        host.Arm(bus.Device);
        Assert(host.Armed && host.Running && host.Device == bus.Device, "not armed");
        Assert(host.LatencyMs == 12 && bus.Silences == 1 && calls == 0, "preroll was audible or latency wrong");
        var packet = MemoryMarshal.Cast<byte, float>(bus.Pull(127));
        float[] expected = [0.25f, -0.5f, 0, 0, 1, -1, 0, 0];
        Assert(packet.Length == 127 * 8 && packet[..8].SequenceEqual(expected) && packet[^1] == 0.125f, "bad packet");
        Assert(bus.Pull(960).All(b => b == 0), "leak from preceding packet");
        host.Panic();
        host.Panic();
        Assert(!host.Running && !host.Armed && host.Device == null && host.Fault == null, "panic failed");
        Assert(bus.Stops == 1 && bus.Resets == 1 && bus.Writes == 2 && calls == 2, "wrong stop or queue reset");
        Assert(host.Packets == 2 && host.OutputFrames == 1087, "telemetry mismatch");
    }

    private static void IntegerStream()
    {
        foreach (var (bits, valid) in new[] { (16, 16), (24, 24), (24, 20), (32, 24), (32, 32) })
        {
            using var bus = new MemoryClient(1, 48000, 4, bits, valid, 1);
            float[] values = [-1, -0.5f, 0, 0.5f, 1];
            using var host = Virtual(bus, (data, _) => values.CopyTo(data));
            host.Arm(bus.Device);
            var bytes = bus.Pull((uint)values.Length);
            long max = 1L << (bits - 1);
            long[] expected = [-max, -max / 2, 0, max / 2, max - (1L << (bits - valid))];
            int k = 0;
            foreach (var value in expected)
                for (int n = 0; n < bits; n += 8)
                    Assert(bytes[k++] == (byte)(value >> n), $"PCM {bits}/{valid}");
        }
    }

    private static void StaleEndpoint()
    {
        using var original = new MemoryClient();
        var selected = original.Device;
        foreach (var stale in new[] { selected with { Name = "Changed" }, selected with { Id = "unknown" },
                                    selected with { Rate = 44100 }, selected with { Channels = 4 },
                                    selected with { ChannelMask = 12 } })
        {
            using var bus = new MemoryClient();
            using var host = Virtual(bus);
            Throws<InvalidOperationException>(() => host.Arm(stale));
            host.Panic();
            Assert(host.Fault != null && !host.Armed && bus.Initializes == 0, "stale output accepted");
        }
    }

    private static void InvalidArm()
    {
        using var bus = new MemoryClient();
        using var host = Virtual(bus);
        host.Arm(bus.Device);
        Throws<ArgumentOutOfRangeException>(() => host.StartDiscard(0));
        Throws<ArgumentOutOfRangeException>(() => host.Arm(bus.Device with { Channels = 33 }));
        Throws<ArgumentException>(() => host.Arm(bus.Device with { Id = "" }));
        Throws<ArgumentException>(() => host.Arm(bus.Device with { Rate = 8000 }));
        Throws<ArgumentNullException>(() => host.Arm(null!));
        host.Panic();
        Assert(!host.Armed && !host.Running && bus.OpenCount == 1 && bus.Resets == 1, "bad arm retained previous stream");
    }

    private static void Failures()
    {
        foreach (string kind in new[] { "open", "loss", "submit", "reset" })
        {
            using var bus = new MemoryClient { FailStart = kind == "open", FailSubmit = kind == "submit",
                                             FailReset = kind == "reset" };
            using var host = Virtual(bus);
            if (kind == "open") Throws<InvalidOperationException>(() => host.Arm(bus.Device));
            else
            {
                host.Arm(bus.Device);
                if (kind == "reset") host.Flush();
                else
                {
                    bus.Invalidated = kind == "loss";
                    bus.Ask(480);
                }
            }
            Eventually(() => host.Fault != null && !host.Running && !host.Armed, "failed to revoke on " + kind);
            host.Panic();
            Assert(bus.OpenCount == 1 && bus.Writes == 0 && bus.Starts <= 1, "retry or leaked packet");
            host.StartDiscard(2);
            Assert(!host.Armed && host.Running && host.Fault == null && bus.OpenCount == 1, "explicit discard recovery");
        }
    }

    private static void RenderFailure()
    {
        using var bus = new MemoryClient();
        using var host = Virtual(bus, (data, _) =>
        {
            data.Fill(0.5f);
            throw new InvalidOperationException("Simulated render failure");
        });
        host.Arm(bus.Device);
        bus.Ask(480);
        Eventually(() => host.Fault == "Simulated render failure", "missing callback fault");
        host.Panic();
        Assert(bus.Writes == 0 && bus.Resets == 1 && !host.Armed, "render exception leaked audio");
    }

    private static void CancelWrite()
    {
        using var bus = new MemoryClient { FreezeWrite = true };
        using var host = Virtual(bus, (data, _) => data.Fill(0.25f));
        host.Arm(bus.Device);
        bus.Ask(480);
        Assert(bus.Waiting.Wait(1200), "write did not block as requested");
        var panic = Task.Run(host.Panic);
        Eventually(() => !host.Armed, "revocation delayed");
        bus.Resume.Set();
        Assert(panic.Wait(1200) && host.Fault == null, "panic stuck");
        Assert(bus.Writes == 0 && bus.Silences == 2 && bus.Resets == 1, "late non-silent commit");
    }

    private static void CancelStartup()
    {
        using var bus = new MemoryClient { FreezeOpen = true };
        using var host = Virtual(bus);
        var starting = Task.Run(() => Throws<InvalidOperationException>(() => host.Arm(bus.Device)));
        Assert(bus.Waiting.Wait(1200), "open did not block as requested");
        // This invokes the bounded stop path. Simulate a driver returning afterwards.
        host.Panic();
        Assert(!host.Armed && host.Fault != null, "timed-out startup still active");
        bus.Resume.Set();
        Assert(starting.Wait(1600), "cancelled startup did not finish");
        host.Panic();
        Assert(bus.Starts == 0 && bus.Writes == 0 && bus.OpenCount == 1, "late startup permitted");
    }

    private static void EndpointTimeout()
    {
        using var bus = new MemoryClient();
        using var host = Virtual(bus);
        host.Arm(bus.Device);
        Eventually(() => !host.Armed && host.Fault != null, "no event watchdog");
        host.Panic();
        Assert(bus.OpenCount == 1 && bus.Resets == 1 && bus.Writes == 0, "watchdog did not close");
    }

    private static void SlowRender()
    {
        using var bus = new MemoryClient();
        int calls = 0;
        using var host = Virtual(bus, (_, _) =>
        {
            if (++calls == 1) Thread.Sleep(35);
        });
        host.Arm(bus.Device);
        bus.Pull(480);
        Thread.Sleep(35);
        bus.Pull(960);
        host.Panic();
        Assert(host.PeakRenderMs > 20 && host.Dropouts == 2, "over-budget callback or starvation not counted");
        Assert(host.LatePulls == 1 && host.SlowFills == 1, "distinct queue and fill pressure not counted");
        Assert(!host.MultimediaScheduling, "closed session still claims a multimedia schedule");
        using var lease = new RenderSchedule();
        bool registered = lease.Active;
        lease.Dispose();
        Assert(!lease.Active && (!registered || lease.Reverted), "MMCSS lease did not release on the acquiring thread");
        Console.WriteLine($"      MMCSS available {registered}, released {lease.Reverted}. Late pull {host.LatePulls}, slow fill {host.SlowFills}.");
        Console.WriteLine($"      injected callback {host.PeakRenderMs:F3} ms + empty queue -> {host.Dropouts} pressure events");
    }

    private static void StuckRender()
    {
        using var bus = new MemoryClient();
        using var blocked = new ManualResetEventSlim(false);
        using var resume = new ManualResetEventSlim(false);
        using var host = Virtual(bus, (data, _) =>
        {
            blocked.Set();
            Assert(resume.Wait(2500), "long-running test callback was not released");
            data.Fill(0.5f);
        });
        host.Arm(bus.Device);
        bus.Ask(480);
        Assert(blocked.Wait(1200), "callback missing");
        var elapsed = Stopwatch.StartNew();
        host.Panic();
        Assert(elapsed.ElapsedMilliseconds < 1300 && !host.Armed && host.Fault != null, "unbounded stop");
        Throws<InvalidOperationException>(() => host.StartDiscard());
        resume.Set();
        host.Panic();
        Assert(bus.Writes == 0 && bus.Resets == 1, "blocked callback leaked a packet");
        host.StartDiscard();
        host.Panic();
    }

    private static void Flush()
    {
        using var bus = new MemoryClient(2, 44100);
        bool silence = false;
        using var host = Virtual(bus, (data, _) =>
        {
            if (!silence) data.Fill(0.125f);
        });
        host.Arm(bus.Device);
        Assert(Math.Abs(host.LatencyMs - (12 + 48.5 / 48)) < 0.001, "FIR delay omitted");
        Assert(bus.Pull(441).Any(b => b != 0), "no calibration pulse");
        silence = true;
        for (int i = 0; i < 10; i++)
        {
            host.Flush();
            Assert(host.Armed && bus.Pull(441).All(b => b == 0), "seek leaked pre-reset filter state");
        }
        host.Panic();
        Assert(bus.Resets == 11 && bus.Starts == 11 && bus.Silences == 11, "bad flush lifecycle");
    }

    private static void Discard(int target)
    {
        long frames = 0;
        int opens = 0;
        using var host = new AudioHost((span, channels) =>
        {
            Assert(channels == 8, "incorrect discard channel count");
            Interlocked.Add(ref frames, span.Length / channels);
            for (int sample = 0; sample < span.Length; sample += channels * 240)
                span[sample] = 0.1f;
        }, (_, _) =>
        {
            opens++;
            throw new InvalidOperationException("Discard must never open a device");
        });
        var watch = Stopwatch.StartNew();
        host.StartDiscard(8);
        Assert(host.Running && !host.Armed && host.Device == null, "discard appeared armed");
        Eventually(() => host.OutputFrames >= target * 480L || host.Fault != null, "discard timed out", target * 12 + 2000);
        double elapsed = watch.Elapsed.TotalSeconds;
        var panic = Stopwatch.StartNew();
        host.Panic();
        panic.Stop();
        long end = frames;
        Thread.Sleep(50);
        Assert(opens == 0 && host.Fault == null && !host.Running && end == frames, "discard stopped incorrectly");
        Assert(host.LatencyMs == 0 && elapsed >= target * 0.009 && elapsed <= target * 0.012 + 1, "discard clock error");
        Console.WriteLine($"      {end} frames in {elapsed:F3} s, {host.Packets} packets, {host.Dropouts} pressure events," +
                          $" peak callback {host.PeakRenderMs:F3} ms, stop {panic.Elapsed.TotalMilliseconds:F3} ms");
    }

    private static void Restart()
    {
        var host = new AudioHost(Silence);
        for (int i = 0; i < 60; i++)
        {
            host.StartDiscard(i % 32 + 1);
            host.Flush();
            host.Panic();
            Assert(!host.Armed && !host.Running && host.Fault == null, "restart did not close");
        }
        host.Dispose();
        host.Dispose();
        Throws<ObjectDisposedException>(() => host.StartDiscard());
    }
}

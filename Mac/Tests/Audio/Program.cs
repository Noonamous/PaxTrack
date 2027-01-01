using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using PaxTrack;

// Output lifecycle on macOS. The scenarios follow Tests/Audio/Program.cs, against
// the CoreAudio sink. Every device is simulated. Nothing is opened or heard.
internal static partial class Program
{
    private static int passed, checks;
    private static readonly RenderAudio Silence = (packet, _) => packet.Clear();

    public static int Main(string[] args)
    {
        CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
        Console.WriteLine($"PaxTrack macOS output verification | {DateTimeOffset.UtcNow:O}");
        Console.WriteLine($"{RuntimeInformation.OSDescription} | .NET {Environment.Version} | {RuntimeInformation.ProcessArchitecture}");
        Console.WriteLine("Simulated CoreAudio devices and discard only. The queue and callback are the shipped C code.");
        try
        {
            Check("device discovery filters what cannot be used and hides nothing else", Discovery);
            Check("stream layout, float format, speaker map and error code parsing", Layouts);
            Check("queue bounds, wrap-around, mute, discard and layout mismatch", Queue);
            Check("channel order across one or several streams, protective ceiling, silent preroll", ValidStream);
            Check("identifier, name, channel, rate and speaker map revalidation", StaleDevice);
            Check("exclusive use by another process", Exclusive);
            Check("invalid arm and duplicate stop", InvalidArm);
            Check("open and start failures release everything", Failures);
            Check("removal, rate change and layout change stop without fallback or auto-rearm", Notices);
            Check("render exception drops packet, no fallback or auto-rearm", RenderFailure);
            Check("panic while a packet is in flight", CancelWrite);
            Check("panic while a device is opening", CancelStartup);
            Check("unresponsive device stops without reconnection", DeviceTimeout);
            Check("starvation telemetry and overload notices", Starvation);
            Check("revocation survives a blocked callback, prevents overlapping sessions", StuckRender);
            Check("repeatable flush, no queued samples across seek", Flush);
            Check("exact common clock at irregular device cycles", ExactClock);
            Check("44.1, 88.2 and 96 kHz devices through the real mixer, guide isolation", MixerRates);
            Check("two-thread queue stress, no lost, repeated or torn frame", Stress);
            Check("passband fidelity, anti-aliasing, phase alignment and DC gain", Filter);
            Check("converter timing and steady-state allocations", Benchmark);
            Check("real-time discard clock and software panic", Discard);
            Check("repeated starts and disposal", Restart);
            Console.WriteLine($"PASS {passed} groups, {checks} assertions. No Mac, hardware latency or audible output validated.");
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"FAIL after {passed} groups: {ex}");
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
        checks++;
        if (!condition) throw new InvalidOperationException(issue);
    }

    private static void Eventually(Func<bool> condition, string issue, int ms = 1600) =>
        Assert(SpinWait.SpinUntil(condition, ms), issue);

    private static void Throws<T>(Action act, string? contains = null) where T : Exception
    {
        try { act(); }
        catch (T e) { Assert(contains == null || e.Message.Contains(contains, StringComparison.OrdinalIgnoreCase), "wording: " + e.Message); return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}");
    }

    private static void Discovery()
    {
        var system = new SimulatedAudio(2, 6);
        SimulatedAudio.Unit Extra(uint id, string name, Action<SimulatedAudio.Unit> change)
        {
            var unit = new SimulatedAudio.Unit { Item = id, Uid = "u" + id, Name = name };
            change(unit);
            system.Units.Add(unit);
            return unit;
        }
        Extra(1, "Zulu", _ => { });
        Extra(2, "alpha", _ => { });
        Extra(3, "Hidden", u => u.Hidden = true);
        Extra(4, "Dead", u => u.Alive = false);
        Extra(5, "Input only", u => u.Streams = []);
        Extra(6, "Too wide", u => u.Streams = [32, 2]);
        Extra(7, "Slow", u => u.Rate = 16000);
        Extra(8, "Fractional", u => u.Rate = 47952.048);
        Extra(9, "Integer", u => u.Float = false);
        Extra(10, " ", _ => { });
        Extra(11, "Vanishing", u => u.ThrowOnRead = true);
        Extra(12, "Alpha", u => u.Rate = 192000);
        var found = CoreAudioSink.Enumerate(system);
        Assert(found.Select(d => d.Name).SequenceEqual(["alpha", "Alpha", "Test interface", "Zulu"]) ||
               found.Select(d => d.Name).SequenceEqual(["Alpha", "alpha", "Test interface", "Zulu"]), "wrong list: " + string.Join(", ", found.Select(d => d.Name)));
        Assert(found.Single(d => d.Name == "Test interface") is { Channels: 8, Rate: 48000, Id: "simulated:main" }, "streams were not combined");
        Assert(system is { Opened: 0, Started: 0, Watching: 0 }, "discovery opened a device");
        if (!OperatingSystem.IsMacOS()) Assert(AudioHost.Devices().Count == 0, "development host lists devices");
    }

    private static void Layouts()
    {
        static byte[] Words(params uint[] words) => MemoryMarshal.AsBytes<uint>(words).ToArray();
        Assert(CoreAudio.ReadBuffers(Words(2, 0, 2, 0, 0, 0, 6, 0, 0, 0)).SequenceEqual([2, 6]), "buffer list");
        Assert(CoreAudio.ReadBuffers(Words(0, 0)).Length == 0 && CoreAudio.ReadBuffers([]).Length == 0, "empty list");
        Throws<NotSupportedException>(() => CoreAudio.ReadBuffers(Words(3, 0, 2, 0, 0, 0)));
        static uint[] Speakers(params uint[] labels)
        {
            var words = new List<uint> { 0, 0, (uint)labels.Length };
            foreach (uint label in labels) words.AddRange([label, 0, 0, 0, 0]);
            return words.ToArray();
        }
        Assert(CoreAudio.ReadMask(Words(Speakers(1, 2)), 2) == 3, "stereo labels");
        Assert(CoreAudio.ReadMask(Words(Speakers(1, 2, 3, 4, 5, 6)), 6) == 0x3f, "5.1 labels");
        Assert(CoreAudio.ReadMask(Words(Speakers(1, 2, 3, 4, 5, 6, 10, 11)), 8) == 0x63f, "7.1 labels");
        Assert(CoreAudio.ReadMask(Words(Speakers(2, 1)), 2) == 0, "reordered speakers must not be relabelled");
        Assert(CoreAudio.ReadMask(Words(Speakers(1, uint.MaxValue)), 2) == 0, "unknown label");
        Assert(CoreAudio.ReadMask(Words(Speakers(1, 2)), 8) == 0, "partial map");
        Assert(CoreAudio.ReadMask(Words(1 << 16, 0x3f, 0), 6) == 0x3f, "bitmap");
        Assert(CoreAudio.ReadMask(Words(101 << 16 | 2, 0, 0), 2) == 3 && CoreAudio.ReadMask(Words(101 << 16 | 2, 0, 0), 4) == 0, "stereo tag");
        Assert(CoreAudio.ReadMask([1, 2, 3], 2) == 0, "short layout");
        var format = new CoreAudio.StreamFormat { Rate = 48000, Id = CoreAudio.Code("lpcm"), Flags = 9, Bits = 32, Channels = 2, BytesPerFrame = 8, FramesPerPacket = 1, BytesPerPacket = 8 };
        Assert(CoreAudio.Native(format), "native float");
        foreach (uint flags in new uint[] { 8, 1, 1 | 8 | 2, 1 | 8 | 32, 4 | 8 }) Assert(!CoreAudio.Native(format with { Flags = flags }), "accepted flags " + flags);
        Assert(!CoreAudio.Native(format with { Bits = 24 }) && !CoreAudio.Native(format with { BytesPerFrame = 4 }) && !CoreAudio.Native(format with { Id = 1 }), "accepted format");
        Assert(CoreAudio.Code("glob") == 0x676c6f62 && CoreAudioException.Code(0x21646576) == "!dev" && CoreAudioException.Code(-50) == "-50", "codes");
        Assert(Marshal.SizeOf<CoreAudio.StreamFormat>() == 40 && Marshal.SizeOf<MacNative.SinkState>() == 40 && MacNative.PaxAbi() == MacNative.Abi, "ABI sizes");
    }

    private static unsafe void Queue()
    {
        Assert(MacNative.PaxSinkCreate(0, 10) == 0 && MacNative.PaxSinkCreate(33, 10) == 0 && MacNative.PaxSinkCreate(1, 0) == 0 && MacNative.PaxSinkCreate(1, 96001) == 0, "invalid queue");
        var system = new SimulatedAudio(1);
        nint queue = MacNative.PaxSinkCreate(1, 100);
        system.Frozen = true;
        system.Watch(41, queue, true);
        system.Start(41, 0);
        float[] ramp = Enumerable.Range(1, 200).Select(i => i / 1000f).ToArray();
        fixed (float* p = ramp)
        {
            Assert(MacNative.PaxSinkWrite(queue, p, 70) == 70, "write");
            Assert(system.Pull(10).All(x => x == 0), "a new queue is not muted");
            MacNative.PaxSinkMute(queue, 0);
            Assert(system.Pull(50).SequenceEqual(ramp[10..60]), "muted frames were not consumed in time");
            Assert(MacNative.PaxSinkWrite(queue, p + 70, 130) == 90, "capacity exceeded");
            Assert(system.Pull(60).SequenceEqual(ramp[60..120]), "wrap");
            var tail = system.Pull(60);
            Assert(tail[..40].SequenceEqual(ramp[120..160]) && tail[40..].All(x => x == 0), "underrun tail is not silence");
            Assert(system.State() is { Underruns: 1, Queued: 0, Consumed: 160 }, "underrun count");
            MacNative.PaxSinkWrite(queue, p, 30);
            MacNative.PaxSinkDiscard(queue);
            Assert(MacNative.PaxSinkDiscarded(queue) == 0, "discard acknowledged by producer");
            MacNative.PaxSinkWrite(queue, p + 100, 5);
            Assert(system.Pull(5).SequenceEqual(ramp[100..105]) && MacNative.PaxSinkDiscarded(queue) == 1, "discarded frames were heard");
            MacNative.PaxSinkWrite(queue, p, 30);
            Assert(system.Pull(10, [2]).All(x => x == 0) && (system.State().Flags & MacNative.Layout) != 0 && system.State().Queued == 30, "changed layout was played");
            MacNative.PaxSinkMute(queue, 1);
            Assert(system.Pull(10).All(x => x == 0), "mute");
        }
        Assert(MacNative.PaxSinkDestroy(queue) == 1, "destroy");
    }

    private static void ValidStream()
    {
        foreach (int[] layout in new[] { new[] { 8 }, [2, 6], [1, 1, 1, 1, 1, 1, 1, 1], [2, 2, 2, 2] })
        {
            var system = new SimulatedAudio(layout) { Main = { Mask = 0x63f } };
            int calls = 0;
            using var host = system.Host((data, ch) =>
            {
                Assert(ch == 8, "missing channels");
                if (++calls != 1) return;
                data[0] = 0.25f; data[1] = -0.5f; data[2] = float.NaN; data[3] = float.PositiveInfinity;
                data[4] = 2; data[5] = -2; data[6] = float.NegativeInfinity; data[7] = .75f; data[^1] = 0.125f;
            });
            Assert(!host.Armed && !host.Running && host.Fault == null && system.Opened == 0, "initial state");
            host.Arm(system.Device);
            Assert(host.Armed && host.Running && host.Device == system.Device && system.Watching == 1, "not armed");
            Assert(host.LatencyMs == 1000d * (2400 + 480 + 96) / 48000, "latency " + host.LatencyMs);
            // 2,400 frames of silence, one 480-frame cycle already taken.
            Eventually(() => calls >= 1 && system.State().Queued == 2400, "not refilled");
            Assert(system.Pull(1920).All(x => x == 0), "preroll was audible");
            var packet = system.Pull(480);
            float[] expected = [0.25f, -0.5f, 0, 0, 1, -1, 0, .75f];
            Assert(packet[..8].SequenceEqual(expected) && packet[^1] == 0.125f && packet[8..^1].All(x => x == 0), "bad packet");
            host.Panic();
            Assert(!host.Armed && !host.Running && host.Fault == null && system is { Stopped: 1, Detached: 1, Watching: 0 }, "panic left the device open");
            Assert(system.Pull(100).Length == 0, "still running");
        }
    }

    private static void StaleDevice()
    {
        foreach (Action<SimulatedAudio.Unit> change in new Action<SimulatedAudio.Unit>[]
        {
            u => u.Name = "Renamed", u => u.Streams = [4], u => u.Rate = 44100, u => u.Mask = 3, u => u.Uid = "another",
            u => u.Alive = false, u => u.Float = false
        })
        {
            var system = new SimulatedAudio(2);
            var reviewed = system.Device;
            change(system.Main);
            using var host = system.Host(Silence);
            Throws<InvalidOperationException>(() => host.Arm(reviewed));
            Assert(!host.Armed && host.Fault != null && system is { Opened: 0, Started: 0 }, "stale device opened");
        }
        // A same-named default device must never be substituted.
        var pair = new SimulatedAudio(2);
        var gone = pair.Device;
        pair.Main.Uid = "replacement";
        using var other = pair.Host(Silence);
        Throws<InvalidOperationException>(() => other.Arm(gone), "no longer active");
    }

    private static void Exclusive()
    {
        var system = new SimulatedAudio(2) { Main = { Owner = Environment.ProcessId + 1 } };
        using var host = system.Host(Silence);
        Throws<InvalidOperationException>(() => host.Arm(system.Device), "exclusive");
        system.Main.Owner = -1;
        host.Arm(system.Device);
        Assert(host.Armed, "released device refused");
    }

    private static void InvalidArm()
    {
        var system = new SimulatedAudio(2);
        using var host = system.Host(Silence);
        host.Panic(); host.Panic();
        host.Arm(system.Device);
        Throws<ArgumentNullException>(() => host.Arm(null!));
        Assert(!host.Armed && system.Stopped == 1, "a missing selection must disarm");
        Throws<ArgumentException>(() => host.Arm(system.Device with { Id = " " }));
        Throws<ArgumentException>(() => host.Arm(system.Device with { Rate = 8000 }));
        Throws<ArgumentOutOfRangeException>(() => host.Arm(system.Device with { Channels = 33 }));
        host.Dispose();
        host.Dispose();
        Throws<ObjectDisposedException>(() => host.Arm(system.Device));
    }

    private static void Failures()
    {
        var system = new SimulatedAudio(2) { FailAttach = true };
        using (var host = system.Host(Silence))
        {
            Throws<InvalidOperationException>(() => host.Arm(system.Device), "open the output (nope)");
            Assert(!host.Armed && system is { Watching: 0, Started: 0 }, "failed open leaked a listener");
            system.FailAttach = false;
            system.FailStart = true;
            Throws<InvalidOperationException>(() => host.Arm(system.Device), "start the output");
            Assert(!host.Armed && system is { Watching: 0, Detached: 1, Stopped: 0 }, "failed start leaked a callback");
            system.FailStart = false;
            host.Arm(system.Device);
            Assert(host.Armed && host.Fault == null, "explicit retry");
        }
        foreach (int buffer in new[] { 0, 9000 })
        {
            var odd = new SimulatedAudio(2) { Main = { Buffer = buffer } };
            using var host = odd.Host(Silence);
            Throws<InvalidOperationException>(() => host.Arm(odd.Device), "buffer");
        }
        var frozen = new SimulatedAudio(2) { Frozen = true };
        using var stuck = frozen.Host(Silence);
        Throws<InvalidOperationException>(() => stuck.Arm(frozen.Device), "did not start");
        Assert(frozen is { Stopped: 1, Detached: 1, Watching: 0 }, "device that never ran was left open");
    }

    private static void Notices()
    {
        foreach (var (selector, words) in new[] { ("livn", "removed"), ("nsrt", "changed"), ("slay", "changed") })
        {
            var system = new SimulatedAudio(2);
            using var host = system.Host(Silence);
            host.Arm(system.Device);
            system.Notify(selector);
            Eventually(() => !host.Armed && host.Fault != null, "notice ignored");
            Assert(host.Fault!.Contains(words), host.Fault!);
            Thread.Sleep(40);
            Assert(system.Opened == 1 && !host.Running, "reconnected");
            host.Panic();
            host.Arm(system.Device);
            Assert(host.Armed && host.Fault == null, "explicit re-arm");
        }
        var wide = new SimulatedAudio(2);
        using var live = wide.Host((d, _) => d.Fill(.5f));
        live.Arm(wide.Device);
        Eventually(() => wide.State().Queued == 2400, "fill");
        Assert(wide.Pull(480, [4]).All(x => x == 0), "unexpected stream layout was fed");
        Eventually(() => live.Fault != null, "layout change ignored");
        wide.Notify("over");
    }

    private static void RenderFailure()
    {
        var system = new SimulatedAudio(2);
        int calls = 0;
        using var host = system.Host((data, _) =>
        {
            data.Fill(.5f);
            if (++calls == 2) throw new InvalidDataException("Bad render");
        });
        host.Arm(system.Device);
        for (int i = 0; i < 4 && host.Fault == null; i++) { system.Pull(480); Thread.Sleep(20); }
        Eventually(() => host.Fault == "Bad render" && !host.Armed, "render error hidden");
        Eventually(() => system.Stopped == 1, "device left running");
        Assert(calls == 2 && system.Opened == 1, "render retried");
    }

    private static void CancelWrite()
    {
        var system = new SimulatedAudio(2);
        using var entered = new ManualResetEventSlim();
        using var release = new ManualResetEventSlim();
        var host = system.Host((data, _) => { data.Fill(1); entered.Set(); release.Wait(); });
        host.Arm(system.Device);
        Assert(entered.Wait(1000), "no render");
        var stop = Task.Run(host.Panic);
        Eventually(() => !host.Armed, "revocation waited for render");
        release.Set();
        Assert(stop.Wait(1000) && host.Fault == null, "panic did not finish");
        Assert(system is { Stopped: 1, Detached: 1 } && host.Packets == 0, "revoked packet submitted");
        host.Dispose();
    }

    private static void CancelStartup()
    {
        using var hold = new ManualResetEventSlim();
        var system = new SimulatedAudio(2) { HoldAttach = hold };
        using var host = system.Host(Silence);
        var arm = Task.Run(() => host.Arm(system.Device));
        Eventually(() => system.Opened == 1, "not opening");
        var watch = Stopwatch.StartNew();
        var panic = Task.Run(host.Panic);
        Thread.Sleep(30);
        hold.Set();
        try { arm.Wait(); Assert(false, "cancelled arm succeeded"); } catch (AggregateException) { }
        panic.Wait();
        Assert(watch.ElapsedMilliseconds < 1500 && !host.Armed && system.Started == 0 && system.Watching == 0, "cancelled device started");
    }

    private static void DeviceTimeout()
    {
        var system = new SimulatedAudio(2);
        using var host = system.Host(Silence);
        host.Arm(system.Device);
        var clock = Stopwatch.StartNew();
        Eventually(() => host.Fault != null, "stall undetected", 3000);
        Assert(clock.ElapsedMilliseconds is > 350 and < 1200 && host.Fault!.Contains("stopped accepting"), $"{clock.ElapsedMilliseconds} ms {host.Fault}");
        Thread.Sleep(50);
        Assert(system.Opened == 1 && !host.Armed, "reconnected");
    }

    private static void Starvation()
    {
        var system = new SimulatedAudio(2);
        int delay = 0;
        using var host = system.Host((_, _) => { if (delay > 0) Thread.Sleep(delay); });
        host.Arm(system.Device);
        Eventually(() => system.State().Queued == 2400, "fill");
        Assert(host.Dropouts == 0 && host.LatePulls == 0, "early dropout");
        for (int i = 0; i < 12; i++) system.Pull(480); // More than the queue holds, at once.
        Eventually(() => host.LatePulls >= 1, "underrun not reported");
        long late = host.LatePulls;
        Eventually(() => system.State().Queued == 2400, "recovery");
        delay = 45;
        system.Pull(480);
        Eventually(() => host.SlowFills >= 1, "slow render not reported");
        delay = 0;
        Assert(host.Armed && host.PeakRenderMs >= 40 && host.Dropouts >= late + 1, "telemetry");
        system.Notify("over");
        Assert(system.State().Overloads == 1 && host.Armed, "an overload notice is diagnostic");
    }

    private static void StuckRender()
    {
        var system = new SimulatedAudio(2);
        using var release = new ManualResetEventSlim();
        using var entered = new ManualResetEventSlim();
        var host = system.Host((data, _) => { data.Fill(1); entered.Set(); release.Wait(); });
        host.Arm(system.Device);
        entered.Wait();
        var watch = Stopwatch.StartNew();
        host.Panic();
        Assert(watch.ElapsedMilliseconds < 700 && !host.Armed && host.Fault!.Contains("did not close"), "blocked UI");
        Throws<InvalidOperationException>(() => host.StartDiscard(2));
        release.Set();
        Eventually(() => system.Stopped == 1, "late worker did not close");
        host.StartDiscard(2);
        Assert(host.Running && !host.Armed, "recovery");
        host.Dispose();
    }

    private static void Flush()
    {
        var system = new SimulatedAudio(2);
        float value = .25f;
        using var host = system.Host((data, _) => data.Fill(value));
        host.Arm(system.Device);
        using var pump = new CancellationTokenSource();
        var heard = new List<float>();
        bool record = false;
        var device = Task.Run(() =>
        {
            while (!pump.IsCancellationRequested)
            {
                var packet = system.Pull(480);
                lock (heard) if (record) heard.AddRange(packet);
                Thread.Sleep(3);
            }
        });
        for (int round = 0; round < 40; round++)
        {
            Thread.Sleep(8);
            value = 0;
            Thread.MemoryBarrier();
            host.Flush();
            lock (heard) { heard.Clear(); record = true; }
            Assert(host.Armed && host.Fault == null, "flush failed: " + host.Fault);
            float next = value = round % 2 == 0 ? .5f : -.5f;
            Eventually(() => { lock (heard) return heard.Contains(next); }, "did not resume");
            lock (heard)
            {
                Assert(heard.All(x => x == 0 || x == next), "old audio crossed a seek");
                record = false;
            }
        }
        pump.Cancel();
        device.Wait();
        Assert(host.Dropouts >= 0 && host.Armed, "state");
    }

    private static void ExactClock()
    {
        var system = new SimulatedAudio(3, 1) { Main = { Buffer = 512 } };
        long frame = 0;
        using var host = system.Host((data, ch) =>
        {
            for (int i = 0; i < data.Length; i += ch, frame++)
                for (int c = 0; c < ch; c++) data[i + c] = Sample(frame, c);
        });
        host.Arm(system.Device);
        var random = new Random(611);
        long position = -2400 + 512; // The queue of silence, less the first device cycle.
        for (int i = 0; i < 700; i++)
        {
            int count = random.Next(1, 700);
            Eventually(() => system.State().Queued >= count, "starved");
            var packet = system.Pull(count);
            for (int f = 0; f < count; f++, position++)
                for (int c = 0; c < 4; c++)
                    if (packet[f * 4 + c] != (position < 0 ? 0 : Sample(position, c)))
                        throw new InvalidOperationException($"wrong sample at {position}, channel {c}");
        }
        Assert(position > 200_000 && host.Dropouts == 0, "dropouts in an exact run");
        static float Sample(long frame, int channel) => ((frame * 4 + channel) % 65521 - 32760) / 32768f;
    }

    private static void MixerRates()
    {
        foreach (int rate in new[] { 44100, 48000, 88200, 96000 })
        {
            // Music on 1-2, guide on 3, click on 4. Each lane is a constant or silence.
            var song = new Song
            {
                Frames = Clock.Rate * 8, MasterDb = 0, Click = false, ClickOutput = 4,
                Stems = [new Stem { Name = "Music", Db = 0, Output = 1, Stereo = true, Frames = Clock.Rate * 8, Channels = 1 },
                         new Stem { Name = "Guide", Role = "Guide", Db = 0, Output = 3, Stereo = false, Frames = Clock.Rate * 8, Channels = 1 }]
            };
            var tone = new float[Clock.Rate * 8];
            for (int i = 0; i < tone.Length; i++) tone[i] = .5f * MathF.Sin(MathF.Tau * 400 * i / Clock.Rate);
            var level = new float[tone.Length];
            Array.Fill(level, .25f);
            var mixer = new Mixer();
            mixer.Load(song, [new Pcm(tone, 1), new Pcm(level, 1)]);
            var system = new SimulatedAudio(2, 2) { Main = { Rate = rate, Buffer = rate / 100 } };
            using var host = system.Host(mixer.Render);
            host.Arm(system.Device);
            mixer.Play();
            var output = new List<float>();
            while (output.Count < rate * 4 * 2)
            {
                Eventually(() => system.State().Queued >= rate / 100, "starved");
                output.AddRange(system.Pull(rate / 100));
            }
            int crossings = 0;
            float peak = 0, guide = 0, leak = 0;
            for (int f = rate / 2; f < rate * 3 / 2; f++)
            {
                if (output[(f - 1) * 4] < 0 && output[f * 4] >= 0) crossings++;
                peak = Math.Max(peak, Math.Abs(output[f * 4]));
                guide = Math.Max(guide, output[f * 4 + 2]);
                leak = Math.Max(leak, Math.Abs(output[f * 4 + 3]));
            }
            Assert(crossings is >= 399 and <= 401, $"{rate} Hz pitch {crossings}");
            Assert(peak is > .3f and < .51f && Math.Abs(guide - .25f) < .002f && leak < 1e-6f, $"{rate} Hz level {peak} {guide} {leak}");
            Assert(host.Dropouts == 0, "dropouts");
            long before = mixer.Position;
            host.Panic();
            Thread.Sleep(20);
            Assert(mixer.Position == before || Math.Abs(mixer.Position - before) < rate / 20, "render continued after panic");
        }
    }

    private static unsafe void Stress()
    {
        var system = new SimulatedAudio(2, 3) { Frozen = true };
        nint queue = MacNative.PaxSinkCreate(5, 1009);
        system.Watch(41, queue, true);
        system.Start(41, 0);
        MacNative.PaxSinkMute(queue, 0);
        const int total = 6_000_000;
        var producer = Task.Run(() =>
        {
            var random = new Random(9);
            var block = new float[5 * 400];
            for (int sent = 0; sent < total;)
            {
                int count = Math.Min(total - sent, random.Next(1, 400));
                for (int f = 0; f < count; f++) for (int c = 0; c < 5; c++) block[f * 5 + c] = sent + f + 1;
                int done = 0;
                fixed (float* p = block)
                    while (done < count)
                    {
                        int n = MacNative.PaxSinkWrite(queue, p + done * 5, count - done);
                        if (n == 0) Thread.Yield();
                        done += n;
                    }
                sent += count;
            }
        });
        int next = 1;
        var pick = new Random(10);
        while (next <= total)
        {
            var packet = system.Pull(pick.Next(1, 500));
            for (int i = 0; i < packet.Length; i += 5)
            {
                if (packet[i] == 0) { for (int c = 1; c < 5; c++) if (packet[i + c] != 0) throw new Exception("torn silence"); continue; }
                for (int c = 0; c < 5; c++) if (packet[i + c] != next) throw new Exception($"expected {next}, read {packet[i + c]}");
                next++;
            }
        }
        producer.Wait();
        Assert(next == total + 1 && system.State().Queued == 0, "frames");
        Assert(MacNative.PaxSinkDestroy(queue) == 1, "destroy");
    }

    private static void Discard()
    {
        using var host = new AudioHost(Silence);
        host.StartDiscard(8);
        Assert(host.Running && !host.Armed && host.Device == null, "discard state");
        long start = host.OutputFrames;
        var clock = Stopwatch.StartNew();
        Thread.Sleep(3000);
        double expected = clock.Elapsed.TotalSeconds * 48000, actual = host.OutputFrames - start;
        Console.WriteLine($"      {actual:N0} frames in {clock.Elapsed.TotalSeconds:F3} s, {host.Dropouts} late");
        Assert(Math.Abs(actual - expected) < 1600, $"clock error {actual - expected} frames");
        var stop = Stopwatch.StartNew();
        host.Panic();
        Assert(!host.Running && stop.ElapsedMilliseconds < 100, "slow panic");
        long final = host.OutputFrames;
        Thread.Sleep(50);
        Assert(final == host.OutputFrames, "continued");
    }

    private static void Restart()
    {
        var system = new SimulatedAudio(2);
        using var host = system.Host(Silence);
        for (int i = 0; i < 60; i++)
        {
            if (i % 2 == 0) { host.Arm(system.Device); Assert(host.Armed, "arm"); }
            else { host.StartDiscard(2); Assert(host.Running && !host.Armed, "discard"); }
        }
        host.Panic();
        Assert(system is { Started: 30, Stopped: 30, Detached: 30, Watching: 0 }, "unbalanced device use");
    }
}

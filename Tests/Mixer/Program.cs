using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using PaxTrack;

internal static partial class Suite
{
    private static int _failed;

    public static int Main(string[] args)
    {
        CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;
        Console.WriteLine($"PaxTrack Mixer | {DateTime.UtcNow:O} | {RuntimeInformation.FrameworkDescription} | {RuntimeInformation.ProcessArchitecture}");
        Console.WriteLine("Offline PCM buffers only. Test pulses, silence, metronome clicks and plain synthetic tones. No devices.");
        Check("Empty, rejected loads, malformed buffers and bounds", GuardRails);
        Check("16 synchronized stems, 48,057 frames, irregular reads", Alignment);
        Check("Mute priority, solo isolation, fader ramp and instantaneous gates", Gates);
        Check("Mono, stereo, pan, missing routes and all 32 output lanes", Routing);
        Check("Invalid samples, master headroom, meters and clipping", Limiter);
        Check("Repeated and omitted sections, custom cue and stop", Arrangement);
        Check("Queued jumps, held section, cancellation and duplicate steps", Jumping);
        Check("Cross-section A–B, rewind, seek and clearing", Ranges);
        Check("Seek, tempo clock and 2,000 seeded range trials", Tempo);
        Check("Transparent boundaries and click-suppression taper", Splice);
        Check("Fractional BPM onset accuracy and click isolation", ClickClock);
        Check("Count-in timing, routing, pause and master gate", Lead);
        Check("One in-flight mute preserves other lanes and pending jump", MidPullMute);
        Check("Concurrent rendering and 4,000 control changes", Race);
        Check("Realtime budget and managed allocations", () => Benchmark(args.Contains("--soak") ? 3600 : 600));
        Console.WriteLine(_failed == 0 ? "PASS  All 15 groups" : $"FAIL  {_failed} group(s)");
        return _failed == 0 ? 0 : 1;
    }

    private static void Check(string name, Action run)
    {
        try
        {
            run();
            Console.WriteLine("PASS  " + name);
        }
        catch (Exception ex)
        {
            ++_failed;
            Console.WriteLine("FAIL  " + name + Environment.NewLine + ex);
        }
    }

    private static void Require(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException(message);
    }

    private static void Near(double value, double expected, string label, double tolerance = 1e-6)
    {
        if (!double.IsFinite(value) || Math.Abs(value - expected) > tolerance)
            throw new InvalidOperationException($"{label} expected {expected:R}, received {value:R}");
    }

    private static void Reject<T>(Action action) where T : Exception
    {
        try { action(); } catch (T) { return; }
        throw new InvalidOperationException($"Missing {typeof(T).Name}");
    }

    private static void Silent(ReadOnlySpan<float> samples, string label)
    {
        for (int i = 0; i < samples.Length; ++i)
            if (samples[i] != 0) throw new InvalidOperationException($"{label} leaked {samples[i]} at sample {i}");
    }

    private static void Equal(ReadOnlySpan<float> samples, ReadOnlySpan<float> wanted, string label)
    {
        if (samples.SequenceEqual(wanted)) return;
        Require(samples.Length == wanted.Length, label + " length");
        for (int i = 0; i < samples.Length; ++i)
            if (samples[i] != wanted[i]) throw new InvalidOperationException(
                $"{label} expected {wanted[i]} at {i}, received {samples[i]}");
    }

    private static Stem Mono(int lane) => new() { Output = lane, Stereo = false, Db = 0, Channels = 1 };
    private static Song Make(long frames, params Stem[] stems) =>
        new() { Frames = frames, MasterDb = 0, Stems = stems.ToList() };

    // Exact values and isolated rectangular impulses make off-by-one errors obvious.
    private static float[] Pulses(int frames, int spacing = 7, float peak = 0.125f)
    {
        var values = new float[frames];
        for (int i = 0; i < frames; i += spacing)
            values[i] = (i / spacing % 2 == 0 ? peak : -peak);
        return values;
    }

    private static float[] Constant(int frames, float value) => Enumerable.Repeat(value, frames).ToArray();

    private static float[] Pull(this Mixer mixer, int frames, int channels = 1)
    {
        var buffer = new float[checked(frames * channels)];
        Array.Fill(buffer, float.NaN);
        mixer.Render(buffer, channels);
        return buffer;
    }

    private static Mixer Ready(Song song, params Pcm[] audio)
    {
        var mixer = new Mixer();
        mixer.Load(song, audio);
        return mixer;
    }

    private static void GuardRails()
    {
        var mixer = new Mixer();
        mixer.Play();
        Silent(mixer.Pull(512, 2), "empty mixer");
        Require(!mixer.Playing && mixer.StepIndex == -1, "unexpected initial playback");
        var song = Make(100, Mono(1));
        var pcm = new Pcm(Pulses(100), 1);
        mixer.Load(song, [pcm]);
        Silent(mixer.Pull(100), "load");
        var wrong = Constant(17, 1);
        foreach (int channels in new[] { 0, -1, 33, 2 })
        {
            Array.Fill(wrong, 1);
            mixer.Render(wrong, channels);
            Silent(wrong, "invalid buffer");
        }
        Require(mixer.InvalidBuffers == 4 && mixer.Position == 0, "bad shape accounting");
        Reject<ArgumentException>(() => mixer.Load(song, []));
        Reject<ArgumentException>(() => mixer.Load(song, [new Pcm([0f], 2)]));
        Reject<ArgumentException>(() => mixer.Load(song, [new Pcm([], 0)]));
        song.Sections.Add(new Section { Start = 100 });
        Reject<ArgumentException>(() => mixer.Load(song, [pcm]));
        song.Sections.RemoveAt(1);
        song.Arrangement.Add(new Step { SectionId = "unknown" });
        Reject<ArgumentException>(() => mixer.Load(song, [pcm]));
        song.Arrangement.Clear();
        song.Tempo = double.NaN;
        Reject<ArgumentOutOfRangeException>(() => mixer.Load(song, [pcm]));
        song.Tempo = 1;
        song.Bpm = double.NaN;
        Reject<ArgumentException>(() => mixer.Update(song));
        song.Bpm = 120;
        song.Stems[0] = Mono(1);
        Reject<InvalidOperationException>(() => mixer.Update(song));
        Reject<ArgumentOutOfRangeException>(() => mixer.SetRange(-1, 2));
        Reject<ArgumentOutOfRangeException>(() => mixer.SetRange(1, 101));
        Reject<ArgumentOutOfRangeException>(() => mixer.SetRange(1, 1));
        Reject<ArgumentOutOfRangeException>(() => mixer.Jump(1));
        Reject<ArgumentOutOfRangeException>(() => mixer.Queue(-2));
        Reject<ArgumentOutOfRangeException>(() => mixer.Queue(1));
        mixer.Play();
        Equal(mixer.Pull(100), pcm.Data, "rejected edits changed current mix");
    }

    private static void Alignment()
    {
        const int length = 48_057, lanes = 16;
        var stems = Enumerable.Range(1, lanes).Select(Mono).ToArray();
        var pcm = Enumerable.Range(0, lanes).Select(i =>
            new Pcm(Pulses(length - 211 * i, 317, (i + 1) / 32f), 1)).ToArray();
        var song = Make(length, stems);
        song.Sections.AddRange([new Section { Start = 707 }, new Section { Start = 29_119 }]);
        var m = Ready(song, pcm);
        m.Play();
        var chunks = new[] { 1, 3, 127, 255, 511, 997, 2047 };
        int frame = 0, block = 0;
        while (frame < length)
        {
            int count = chunks[block++ % chunks.Length];
            var result = m.Pull(count, lanes);
            for (int i = 0; i < count; ++i)
                for (int s = 0; s < lanes; ++s)
                {
                    float expected = i + frame < pcm[s].Frames ? pcm[s].Data[i + frame] : 0;
                    if (result[i * lanes + s] != expected)
                        throw new InvalidOperationException($"Alignment error in lane {s + 1} at frame {i + frame}");
                }
            frame += count;
            Require(m.Position == Math.Min(frame, length), "cursor differs from rendered frame count");
        }
        Require(m.Ended && !m.Playing && m.RenderedFrames == length, "song did not end cleanly");
        Silent(m.Pull(200, lanes), "end");
        m.Play();
        m.Seek(317);
        Require(m.Position == 317, "seek not synchronous");
        var after = m.Pull(1, lanes);
        for (int s = 0; s < lanes; ++s) Near(after[s], pcm[s].Data[317], "first frame after seek");
        m.Pause();
        Silent(m.Pull(37, lanes), "pause");
        Require(m.Position == 318 && !m.Playing, "pause advanced");
        m.Play();
        m.Seek(long.MaxValue);
        Require(m.Position == song.Frames && m.Ended, "seek past end");
        m.Seek(long.MinValue);
        Require(m.Position == 0 && !m.Playing && !m.Ended, "negative seek");
        Console.WriteLine("      Inter-stem offset = 0 frames, seek offset = 0 frames, short tails zero-filled");
    }

    private static void Gates()
    {
        var a = Mono(1);
        var b = Mono(2);
        var song = Make(20_000, a, b);
        var m = Ready(song, new Pcm(Constant(20_000, 0.25f), 1), new Pcm(Constant(20_000, 0.5f), 1));
        m.Play();
        Equal(m.Pull(1, 2), [0.25f, 0.5f], "baseline");
        b.Solo = true;
        m.Update(song);
        Equal(m.Pull(1, 2), [0, 0.5f], "solo");
        b.Mute = true;
        m.Update(song);
        Silent(m.Pull(300, 2), "muted solo");
        b.Solo = false;
        m.Update(song);
        var ramp = m.Pull(150, 2);
        Require(ramp[0] > 0 && ramp[0] < 0.25f && ramp[298] == 0.25f, "unmute ramp");
        for (int i = 1; i < ramp.Length; i += 2) Near(ramp[i], 0, "mute after solo");
        a.Db = -6;
        m.Update(song);
        Near(m.Pull(145, 2)[288], 0.25 * Math.Pow(10, -6 / 20.0), "fader");
        a.Db = -60;
        m.Update(song);
        Silent(m.Pull(10, 2), "bottom stop");
        a.Db = 0;
        b.Mute = false;
        m.Update(song);
        m.Pull(144, 2);
        Require(m.Peak(0) > 0 && m.Peak(1) > 0, "meter did not recover");
        song.MasterDb = -60;
        m.Update(song);
        Silent(m.Pull(100, 2), "master");
        song.MasterDb = double.NaN;
        m.Update(song);
        Silent(m.Pull(1, 2), "invalid master");
        song.MasterDb = 0;
        a.Db = double.NaN;
        b.Db = double.PositiveInfinity;
        m.Update(song);
        Silent(m.Pull(200, 2), "invalid stem level");
        Require(m.Position == 1052, "an edit changed transport position");
    }

    private static void Routing()
    {
        var mono = Mono(1);
        mono.Stereo = true;
        var dual = new Stem { Output = 3, Db = 0, Stereo = true, Channels = 2 };
        var song = Make(4096, mono, dual);
        var pcm = new Pcm(Constant(4096, 0.5f), 1);
        var pair = new Pcm(Enumerable.Range(0, 8192).Select(i => i % 2 == 0 ? 0.25f : -0.125f).ToArray(), 2);
        var m = Ready(song, pcm, pair);
        m.Play();
        var center = m.Pull(1, 4);
        Near(center[0], Math.Sqrt(0.5) * 0.5, "mono centre left");
        Near(center[1], center[0], "mono centre right");
        Near(center[2], 0.25, "left unity");
        Near(center[3], -0.125, "right unity");
        mono.Pan = -1;
        dual.Pan = 1;
        m.Update(song);
        Equal(m.Pull(150, 4).AsSpan(149 * 4), [0.5f, 0, 0, -0.125f], "hard pans");
        mono.Output = 0;
        dual.Output = 1;
        dual.Stereo = false;
        m.Update(song);
        Equal(m.Pull(150, 2).AsSpan(149 * 2), [0.0625f, 0], "downmix");
        dual.Stereo = true;
        dual.Output = 2;
        m.Update(song);
        Silent(m.Pull(64, 2), "half of stereo pair");
        dual.Output = 32;
        m.Update(song);
        Silent(m.Pull(64, 32), "out-of-range pair");
        dual.Stereo = false;
        m.Update(song);
        var last = m.Pull(1, 32);
        Silent(last.AsSpan(0, 31), "lane 32 bleed");
        Require(last[31] > 0, "lane 32 missing");
        dual.Output = int.MinValue;
        m.Update(song);
        Silent(m.Pull(11, 2), "corrupt lane");
        var all = Enumerable.Range(1, 32).Select(Mono).ToArray();
        var full = Ready(Make(10, all), all.Select(x => new Pcm([x.Output / 64f], 1)).ToArray());
        full.Play();
        var batch = full.Pull(1, 32);
        for (int i = 0; i < 32; ++i) Near(batch[i], (i + 1) / 64f, "32-channel isolation");
    }

    private static void Limiter()
    {
        var song = Make(100, Mono(1), Mono(1));
        var m = Ready(song, new Pcm([0.75f, -0.75f, float.NaN, float.PositiveInfinity, float.MaxValue], 1),
            new Pcm([0.75f, -0.75f, 0.25f, -0.25f, 0], 1));
        m.Play();
        Equal(m.Pull(4), [1, -1, 0.25f, -0.25f], "clamp");
        Require(m.Clipped == 2 && m.MasterPeak == 1.5f && m.OutputPeak(0) == 1.5f &&
            m.Peak(1) == 0.75f && m.Peak(-1) == 0 && m.OutputPeak(32) == 0, "peak accounting");
        m.ResetClips();
        Require(m.Clipped == 0, "clip reset");
        Equal(m.Pull(1), [1], "extreme finite value");
        Require(m.Clipped == 1 && float.IsFinite(m.MasterPeak), "non-finite meter");
        m.Stop();
        Require(m.MasterPeak == 0 && m.OutputPeak(0) == 0 && m.Peak(1) == 0, "stale meter");
    }
}

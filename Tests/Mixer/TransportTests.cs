using PaxTrack;

internal static partial class Suite
{
    private static (Mixer m, Song song, float[] src) Show()
    {
        var song = Make(48, Mono(1));
        song.Sections = [new() { Start = 0 }, new() { Start = 7 }, new() { Start = 19 },
                         new() { Start = 31 }, new() { Start = 39 }];
        Step Use(int section, int passes = 1) =>
            new() { SectionId = song.Sections[section].Id, Repeats = passes };
        song.Arrangement = [Use(1, 2), Use(0), Use(1), Use(3)];
        var src = Pulses(48, 3);
        var mixer = Ready(song, new Pcm(src, 1));
        mixer.SmoothSplices = false;
        return (mixer, song, src);
    }

    private static void Arrangement()
    {
        var (m, song, source) = Show();
        Require(m.Position == 7 && m.StepIndex == 0 && m.Pass == 1, "first cue");
        m.Play();
        Equal(m.Pull(12), source[7..19], "step one");
        Require(m.Position == 7 && m.Pass == 2 && m.StepIndex == 0 && m.LoopCount == 1, "second pass");
        Equal(m.Pull(19), [..source[7..19], ..source[0..7]], "repeat then reorder");
        Require(m.Position == 7 && m.Pass == 1 && m.StepIndex == 2, "duplicate step identity");
        Equal(m.Pull(24), [..source[7..19], ..source[31..39], 0, 0, 0, 0], "end and silence");
        Require(!m.Playing && m.Ended && m.Position == 39 && m.RenderedFrames == 51, "arrangement end");
        m.Play();
        Require(m.Position == 7 && m.LoopCount == 0, "replay");
        m.Seek(20);
        Require(m.StepIndex == -1, "audition omitted section");
        Equal(m.Pull(13), [..source[20..31], ..source[31..33]], "return from omitted section");
        Require(m.StepIndex == 3, "next included section");
        m.Seek(39);
        m.Pull(9);
        Require(m.Ended && m.Position == song.Frames, "final omitted section");
        m.Stop();
        Require(!m.Playing && !m.Ended && m.Position == 7, "stop cue");
        song.Arrangement.Clear();
        song.Sections.Reverse();
        m.Load(song, [new Pcm(source, 1)]);
        song.Sections.Clear();
        m.Play();
        Equal(m.Pull(source.Length), source, "immutable source-order snapshot");
    }

    private static void Jumping()
    {
        var (m, _, src) = Show();
        m.Jump(2);
        m.Seek(10);
        Require(m.StepIndex == 2 && m.Position == 10 && !m.Playing, "seek duplicate step");
        m.Play();
        m.Loop = true;
        m.Queue(3);
        Require(m.Queued == 3, "queued step");
        Equal(m.Pull(9), src[10..19], "finish queue source");
        Require(m.Position == 31 && m.StepIndex == 3 && m.Queued == -1, "queue before loop");
        m.Queue(0);
        m.Queue(-1);
        Equal(m.Pull(21), [..src[31..39], ..src[31..39], ..src[31..36]], "held loop");
        Require(m.Position == 36 && m.LoopCount == 2, "held position");
        m.Jump(0);
        m.Loop = false;
        m.Queue(2);
        m.Pull(12);
        Require(m.StepIndex == 2 && m.Pass == 1, "queue before repeats");
        m.Jump(0);
        m.Pull(12);
        Require(m.Pass == 2, "repeat index");
        m.Loop = true;
        m.Pull(24);
        Require(m.StepIndex == 0 && m.Pass == 2, "hold preserved repeat");
        m.Loop = false;
        m.Pull(12);
        Require(m.StepIndex == 1 && m.Position == 0, "release held pass");
        m.Queue(3);
        m.Seek(23);
        Require(m.Queued == -1, "seek clears queued jump");
        m.Loop = true;
        m.Pull(12);
        Require(m.StepIndex == -1 && m.Position == 23, "hold audition");
        m.Stop();
        Require(m.Queued == -1 && m.LoopCount == 0 && m.Position == 7, "stop hold");
    }

    private static void Ranges()
    {
        var (m, _, src) = Show();
        m.Queue(3);
        m.Loop = true;
        m.SetRange(11, 33);
        Require(m.Queued == -1 && m.RangeStart == 11 && m.RangeEnd == 33 && m.Position == 11, "range cue");
        m.Queue(1);
        Require(m.Queued == -1, "A–B queue exclusion");
        m.Play();
        var segment = src[11..33];
        Equal(m.Pull(49), [..segment, ..segment, ..segment[..5]], "range across omitted sections");
        Require(m.LoopCount == 2 && m.Position == 16, "range loops");
        m.Seek(31);
        Equal(m.Pull(5), [..src[31..33], ..src[11..14]], "seek in range");
        m.Stop();
        Require(m.Position == 11 && !m.Playing && m.LoopCount == 0, "range stop");
        m.ClearRange();
        Require(m.Position == 11 && m.RangeEnd == 0 && m.Loop, "clear range");
        m.SetRange(8, 20);
        Require(m.Position == 11, "range around playhead");
        m.Jump(3);
        Require(m.RangeEnd == 0 && m.Position == 31, "jump exits range");
        m.SetRange(0, 7);
        m.Seek(7);
        Require(m.RangeEnd == 0 && m.Position == 7, "exclusive end");
        m.SetRange(3, 4);
        m.Play();
        Equal(m.Pull(1001), Constant(1001, src[3]), "single-sample range");
        Require(m.LoopCount == 1001 && m.Position == 3, "single-frame wraps");
    }

    private static void Tempo()
    {
        var random = new Random(70104);
        long tested = 0;
        foreach (double tempo in new[] { 0.8, 0.937, 1.0, 1.083, 1.2 })
        {
            long At(long raw) => (long)Math.Round(raw / tempo);
            var song = Make(1003, Mono(1));
            song.Tempo = tempo;
            song.Sections.AddRange([new() { Start = 124 }, new() { Start = 339 }, new() { Start = 649 },
                                    new() { Start = 889 }, new() { Start = 994 }]);
            var data = Pulses((int)At(song.Frames), 3);
            var m = Ready(song, new Pcm(data, 1));
            m.SmoothSplices = false;
            m.Play();
            Equal(m.Pull(data.Length), data, "processed source order");
            Require(m.Position == song.Frames && m.Ended, "processed source end");
            m.Play();
            foreach (var section in song.Sections)
            {
                m.Seek(section.Start);
                Require(m.Position == section.Start, "exact source marker");
                Equal(m.Pull(3), data.AsSpan((int)At(section.Start), 3), "tempo seek index");
            }
            for (int trial = 0; trial < 400; ++trial)
            {
                int a = trial < 5 ? (int)song.Sections[trial + 1].Start - 1 : random.Next(0, 1001);
                int b = random.Next(a + 2, 1004);
                int first = (int)At(a), length = (int)At(b) - first;
                m.ClearRange();
                m.Seek(a);
                m.SetRange(a, b);
                Require(m.Position == a, "A–B lost exact source position");
                int count = 0;
                long loops = m.LoopCount;
                int limit = length * 3 + 1;
                while (count < limit)
                {
                    int block = Math.Min(random.Next(1, 83), limit - count);
                    var result = m.Pull(block);
                    for (int i = 0; i < block; ++i)
                    {
                        if (result[i] != data[first + (i + count) % length])
                            throw new InvalidOperationException(
                                $"A–B mismatch at tempo {tempo}, trial {trial}, [{a},{b}), sample {i + count}");
                    }
                    count += block;
                    Require(m.Position >= a && m.Position < b && m.Playing, "playhead left A–B");
                    Require(m.LoopCount - loops == count / length, "incorrect frame count on wrap");
                }
                tested += limit;
            }
        }
        Console.WriteLine($"      {tested:N0} frames compared exactly across 5 tempo ratios, random block sizes and 2,000 ranges");
    }

    private static void Splice()
    {
        var song = Make(2000, Mono(1));
        song.Sections.Add(new Section { Start = 1000 });
        var signal = Constant(2000, 0.5f);
        var m = Ready(song, new Pcm(signal, 1));
        m.Play();
        Equal(m.Pull(2000), signal, "contiguous source changed");
        m.Play();
        m.Loop = true;
        var a = m.Pull(945);
        var b = m.Pull(109);
        var c = m.Pull(946);
        var tapered = a.Concat(b).Concat(c).ToArray();
        Require(m.Position == 0 && m.LoopCount == 2 && tapered[926] == 0.5f &&
            tapered[999] > 0 && tapered[999] < 0.01f && tapered[999] == tapered[1000] &&
            tapered[1072] == 0.5f, "taper timing");
        for (int i = 928; i < 1000; ++i)
            Require(tapered[i] <= tapered[i - 1] && tapered[i] == tapered[1999 - i], "asymmetric splice");
        m.Stop();
        m.Play();
        Equal(m.Pull(2000), tapered, "taper depends on callback size");
        m.Stop();
        m.SmoothSplices = false;
        m.Play();
        Equal(m.Pull(2000), signal, "raw-mode taper");
    }

    private static void ClickClock()
    {
        var song = Make(Clock.Rate * 200);
        song.Tempo = 0.92;
        song.Bpm = 137.35;
        song.BeatsPerBar = 7;
        song.Click = true;
        song.ClickOutput = 3;
        song.ClickDb = -12;
        var m = Ready(song);
        m.Play();
        double period = 60d * Clock.Rate / (song.Bpm * song.Tempo);
        int first = 0, beatCount = 0;
        long previous = -1000;
        var output = new float[4 * 523];
        double accentPeak = 0, ordinaryPeak = 0;
        while (beatCount < 360)
        {
            m.Render(output, 4);
            for (int i = 0; i < 523; ++i)
            {
                int sample = 4 * i;
                float tick = output[sample + 2];
                if (output[sample] != 0 || output[sample + 1] != 0 || output[sample + 3] != 0)
                    throw new InvalidOperationException("click leaked to a different lane");
                if (tick == 0) continue;
                long frame = first + i;
                if (frame - previous > 500)
                {
                    long expected = (long)Math.Round(beatCount * period);
                    if (frame != expected) throw new InvalidOperationException(
                        $"Click onset {beatCount} at {frame}, expected {expected}");
                    ++beatCount;
                }
                previous = frame;
                if (beatCount == 1) accentPeak = Math.Max(accentPeak, Math.Abs(tick));
                if (beatCount == 2) ordinaryPeak = Math.Max(ordinaryPeak, Math.Abs(tick));
            }
            first += 523;
            Require(first < Clock.Rate * 195, "missing pulses");
        }
        Require(accentPeak > ordinaryPeak && ordinaryPeak > 0, "missing accent");
        m.Seek(0);
        Silent(m.Pull(200, 2), "invalid click lane");
        song.ClickOutput = 0;
        m.Update(song);
        m.Seek(0);
        Silent(m.Pull(200, 4), "disabled click lane");
        Console.WriteLine("      360 absolute beat onsets at 137.35 BPM × 0.92, maximum observed drift = 0 frames");
    }

    private static void Lead()
    {
        var song = Make(100_000, Mono(1));
        song.Bpm = 197;
        song.Tempo = 1.1;
        song.Click = false;
        song.ClickOutput = 2;
        song.BeatsPerBar = 3;
        song.CountIn = 2;
        song.ClickDb = 0;
        var m = Ready(song, new Pcm(Constant(100_000, 0.25f), 1));
        double period = 60d * Clock.Rate / (song.Bpm * song.Tempo);
        m.Play(true);
        Require(m.CountRemaining == 6 && m.BeatPosition == -6 && m.Position == 0, "count-in start");
        for (int i = 0; i < 6; ++i)
        {
            int frames = (int)Math.Round(period * (i + 1)) - (int)Math.Round(period * i);
            var pair = m.Pull(frames, 2);
            Require(pair[1] > 0 && m.CountRemaining == 5 - i && m.Position == 0, "count-in edge");
            for (int j = 0; j < frames; ++j)
                if (pair[j * 2] != 0) throw new InvalidOperationException("stem leaked into count-in");
        }
        Equal(m.Pull(1, 2), [0.25f, 0], "first frame after count-in");
        m.Stop();
        m.Play(true);
        var both = m.Pull((int)Math.Round(6 * period) + 2, 2);
        Equal(both.AsSpan(both.Length - 4), [0.25f, 0, 0.25f, 0], "count-in within callback");
        m.Stop();
        m.Play(true);
        m.Pull(100, 2);
        m.Pause();
        Require(m.CountRemaining == 0 && m.Position == 0 && !m.Playing, "paused count");
        m.Play();
        Equal(m.Pull(1, 2), [0.25f, 0], "resume without lead");
        m.Stop();
        song.MasterDb = -60;
        m.Update(song);
        m.Play(true);
        Silent(m.Pull(90_000, 2), "master muted count");
        m.Stop();
        song.MasterDb = 0;
        song.ClickOutput = 0;
        m.Update(song);
        m.Play(true);
        Require(m.CountRemaining == 0, "unassigned lead");
        Equal(m.Pull(1, 2), [0.25f, 0], "muted lead avoided");
    }
}

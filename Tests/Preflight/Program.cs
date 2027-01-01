using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using PaxTrack;

internal static class Program
{
    static int groups, checks;
    static string scratch = "";
    static SetLibrary library = null!;
    static string PathFor(TrackSet set, Stem stem) => Path.Combine(library.Root, set.Id, stem.File);
    static CheckReport Inspect(TrackSet set, int channels = 2) => ShowCheck.Inspect(set, library, channels, CancellationToken.None);
    static bool Has(this IReadOnlyList<string> items, string value) => items.Any(s => s.Contains(value, StringComparison.OrdinalIgnoreCase));

    static void Assert(bool condition, string detail)
    {
        if (!condition) throw new InvalidOperationException(detail);
        ++checks;
    }

    static void Group(string title, Action test)
    {
        int initial = checks;
        test();
        ++groups;
        Console.WriteLine($"PASS   {title}   ({checks - initial} checks)");
    }

    static void ExpectCancel(Action action, CancellationToken expected)
    {
        try { action(); }
        catch (OperationCanceledException ex)
        {
            Assert(ex.CancellationToken == expected, "Cancellation must propagate the caller's token.");
            return;
        }
        throw new InvalidOperationException("A cancelled preflight returned a report.");
    }

    static TrackSet Set(int frames = 2048) =>
        new() { Name = "Operator test", Songs = [new() { Title = "Soundcheck", Frames = frames }] };

    static Stem Add(TrackSet set, string name = "Pulse", int channel = 1, bool pair = false, string role = "Music",
                    float level = .2f, int input = 1, int? frames = null, Song? song = null, float? right = null)
    {
        song ??= set.Songs[0];
        var stem = new Stem { Name = name, Output = channel, Stereo = pair, Role = role };
        var n = frames ?? (int)song.Frames;
        float[] data = new float[input * n];
        for (int k = 0; k < n; k += 937)
        {
            data[input * k] = level;
            if (input == 2) data[input * k + 1] = right ?? level;
        }
        library.PutWave(set, stem, new Pcm(data, input));
        song.Stems.Add(stem);
        return stem;
    }

    static Stem Repeat(Stem source, Song song, string name, int channel, bool pair = false, string role = "Music")
    {
        var clone = new Stem
        {
            File = source.File, Channels = source.Channels, Frames = source.Frames, Name = name,
            Output = channel, Stereo = pair, Role = role
        };
        song.Stems.Add(clone);
        return clone;
    }

    static void Metadata()
    {
        var empty = new TrackSet();
        Assert(Inspect(empty).Errors.Has("Add a song"), "An empty set must not arm.");
        Assert(Inspect(Set()).Warnings.Has("no audible send"), "Unconfigured song needs a warning.");
        var valid = Set();
        Add(valid);
        foreach (int n in new[] { -1, 0, 33, int.MaxValue })
        {
            var bad = Inspect(valid, n);
            Assert(bad.Errors.Has("1 to 32") && bad.UniqueFiles == 0, "Invalid endpoint count read an asset.");
        }

        void Reject(Action<TrackSet> breakSet, params string[] expected)
        {
            var s = RunOrder.Clone(valid);
            breakSet(s);
            var problem = Inspect(s);
            Assert(problem.Errors.Count > 0, "Invalid metadata passed.");
            Assert(problem.UniqueFiles == 0 && problem.AudioBytes == 0, "Invalid metadata triggered a media read.");
            foreach (var part in expected)
                Assert(problem.Errors.Has(part), $"Missing “{part}” in {string.Join("  ", problem.Errors)}");
        }

        Reject(s => s.Id = "../bad", "identifier");
        Reject(s => s.Version = 8, "version");
        Reject(s => s.Songs[0].Stems[0].File = "../other.wav", "Soundcheck", "Pulse", "reference");
        Reject(s => s.Songs[0].Stems[0].Role = "Other", "Soundcheck", "Pulse", "role");
        Reject(s => s.Songs[0].Stems[0].Channels = 3, "Soundcheck", "Pulse", "channel");
        Reject(s => s.Songs[0].Stems[0].Pan = double.NaN, "Soundcheck", "Pulse", "pan");
        Reject(s => s.Songs[0].Stems[0].Db = 6.01, "Soundcheck", "Pulse", "level");
        Reject(s => s.Songs[0].CountIn = -1, "Soundcheck", "master");
        Reject(s => s.Songs[0].ClickDb = double.PositiveInfinity, "Soundcheck", "click");
        Reject(s => s.Songs[0].Sections[0].Start = 10, "Soundcheck", "zero");
        Reject(s => s.Songs[0].Arrangement.Add(new Step { SectionId = "missing" }), "Soundcheck", "arrangement");
        Reject(s => s.Songs[0].Stems.Add(s.Songs[0].Stems[0]), "Soundcheck", "Pulse", "repeated");
        Reject(s => s.Songs.Add(s.Songs[0]), "Soundcheck", "song");
        Reject(s => s.Songs[0].Stems.Add(null!), "Soundcheck", "stem");
        Reject(s => s.Songs.Add(null!), "Song 2");
        Reject(s => s.Songs[0].Stems[0].Name = null!, "Soundcheck", "stem");
        Reject(s => s.Songs[0].Stems[0].Name = "Bad\nname", "Soundcheck", "stem");
        Reject(s => s.Songs[0].Sections = null!, "Soundcheck", "section");
        Reject(s => s.SelectedSongId = "None", "selected song");

        var repeated = RunOrder.Clone(valid);
        var song = new Song { Title = "Return", Frames = 2048 };
        repeated.Songs.Add(song);
        Repeat(valid.Songs[0].Stems[0], song, "Feed", 1).Frames++;
        var mismatch = Inspect(repeated);
        Assert(mismatch.Errors.Has("Feed") && mismatch.Errors.Has("Return"), "Duplicate metadata diagnostic did not identify the reference.");

        var tiny = RunOrder.Clone(valid);
        tiny.Songs[0].Tempo = 1.2;
        tiny.Songs[0].Sections.AddRange([new() { Name = "Tight", Start = 2 }, new() { Name = "Skip", Start = 3 }]);
        Assert(Inspect(tiny).Errors.Has("Tight"), "A section that collapses at the processed rate passed review.");
    }

    static void Routes()
    {
        var set = Set();
        var stem = Add(set);
        var song = set.Songs[0];
        for (int channels = 1; channels <= 32; channels++)
        {
            stem.Output = channels; stem.Stereo = false;
            var valid = Inspect(set, channels);
            Assert(valid.Errors.Count == 0 && valid.Warnings.Count == 0, $"Valid mono route {channels} blocked.");
            stem.Stereo = true;
            var invalidPair = Inspect(set, channels);
            Assert(invalidPair.Errors.Has("Pulse") && invalidPair.Errors.Has($"channel {channels + 1}."), "Missing upper stereo lane passed.");
            if (channels > 1)
            {
                stem.Output = channels - 1;
                Assert(Inspect(set, channels).Errors.Count == 0, "Last valid pair blocked.");
            }
            stem.Output = channels; stem.Mute = true;
            Assert(Inspect(set, channels).Errors.Count > 0, "An invalid unmuteable route passed.");
            stem.Mute = false;
            stem.Output = 0;
            Assert(Inspect(set, channels).Errors.Count == 0 && Inspect(set, channels).Warnings.Has("output off"), "Off is a warning.");
        }
        stem.Output = 1; stem.Stereo = false;
        song.ClickOutput = 32;
        Assert(Inspect(set, 1).Errors.Count == 0, "Inactive click channel must not block mono.");
        song.CountIn = 1;
        Assert(Inspect(set).Errors.Has("count-in"), "Count-in with click off must still validate routing.");
        song.CountIn = 0; song.Click = true;
        Assert(Inspect(set).Errors.Has("click"), "Active click outside endpoint passed.");
        song.ClickOutput = 0;
        Assert(Inspect(set).Errors.Has("click"), "Click with off lane passed.");
        song.ClickOutput = 2; song.ClickDb = -60;
        Assert(Inspect(set).Warnings.Has("click fader"), "Muted click not flagged.");
        song.ClickDb = -3;
        Assert(Inspect(set).Warnings.Has("click level"), "Hot click not flagged.");
        var clickOnly = Set();
        clickOnly.Songs[0].Click = true;
        var good = Inspect(clickOnly);
        Assert(good.UniqueFiles == 0 && good.AudioBytes == 0 && good.Errors.Count == 0 && good.Warnings.Count == 0, "A click-only song should work.");
        clickOnly.Songs[0].Click = false; clickOnly.Songs[0].CountIn = 1;
        Assert(Inspect(clickOnly).Warnings.Has("no audible send"), "A count-in alone is silent during playback.");
    }

    static void Isolation()
    {
        var set = Set();
        var song = set.Songs[0];
        var first = Add(set, "Reference", 1, true);
        var cue = Repeat(first, song, "Cue pulse", 3, false, "Guide");
        void Verify(bool expected, int channels = 8)
        {
            var report = Inspect(set, channels);
            Assert(report.Errors.Count == 0, "Unexpected error during valid route check.");
            Assert(report.SharedGuide == expected, "Incorrect shared guide gate.");
            Assert(report.SharedGuide == RunOrder.SharesGuide(song), "Preflight disagrees with live route check.");
            Assert(report.Warnings.Has("shares") == expected, "Shared guide warnings and flag disagree.");
        }
        Verify(false);
        cue.Output = 2; Verify(true);
        Assert(Inspect(set).Warnings.First().Contains("channel 2"), "Missing precise overlapping lane.");
        cue.Stereo = true; cue.Output = 1; Verify(true);
        Assert(Inspect(set).Warnings.First().Contains("channels 1, 2"), "Missing pair overlap.");
        cue.Role = "Click"; cue.Mute = true; cue.Db = -60; first.Solo = true; Verify(true);
        first.Role = "Rhythm"; Verify(true);
        cue.Output = 0; Verify(false);
        song.CountIn = 1; song.ClickOutput = 2; Verify(true);
        song.ClickOutput = 3; Verify(false);
        song.ClickOutput = 1; song.CountIn = 0; song.Click = true; Verify(true);
        song.Click = false; Verify(false);
        first.Output = 31; cue.Output = 32; cue.Stereo = false; Verify(true, 32);
        var split = Set();
        var music = Add(split);
        split.Songs.Add(new Song { Title = "Another song", Frames = 2048 });
        Repeat(music, split.Songs[1], "Another cue", 1, false, "Guide");
        Assert(!Inspect(split).SharedGuide, "Different songs must not be treated as simultaneous.");
    }

    static void RouteMatrix()
    {
        var set = Set(32);
        var song = set.Songs[0];
        var first = Add(set);
        for (int n = 1; n < 12; ++n) Repeat(first, song, $"Test send {n + 1}", 1);
        var rng = new Random(41001);
        string[] roles = ["Music", "Rhythm", "Click", "Guide"];
        int overlaps = 0, isolated = 0;
        foreach (int channels in Enumerable.Range(1, 32))
        {
            for (int pass = 0; pass < 8; pass++)
            {
                song.Click = rng.Next(2) == 0;
                song.CountIn = rng.Next(3) == 1 ? 1 : 0;
                song.ClickOutput = rng.Next(1, channels + 1);
                foreach (var s in song.Stems)
                {
                    s.Role = roles[rng.Next(roles.Length)];
                    s.Mute = rng.Next(2) == 0;
                    s.Solo = rng.Next(4) == 0;
                    s.Stereo = channels > 1 && rng.Next(2) == 0;
                    s.Output = rng.Next(0, channels + (s.Stereo ? 0 : 1));
                }
                var report = Inspect(set, channels);
                Assert(report.Errors.Count == 0, "Randomized valid routing was blocked.");
                Assert(report.SharedGuide == RunOrder.SharesGuide(song), "Runtime and preflight guide isolation disagree.");
                if (report.SharedGuide) ++overlaps; else ++isolated;
                Assert(report.UniqueFiles == 1, "Assignment changes must preserve single-file inspection.");
            }
        }
        Assert(overlaps > 0 && isolated > 0, "Routing cases must span shared and isolated states.");
        Console.WriteLine($"       Randomized valid assignments   {overlaps} shared   {isolated} isolated");
    }

    static void Levels()
    {
        var set = Set();
        var song = set.Songs[0];
        var off = Add(set, "Monitor", channel: 0, role: "Guide");
        var stem = Add(set, "FOH", level: .6f);
        off.Solo = true;
        var warning = Inspect(set).Warnings;
        Assert(warning.Has("solo enabled") && warning.Has("no audible send") && warning.Has("output off"), "Solo on an off lane should expose silence.");
        off.Solo = false; off.Output = 2; off.Mute = true;
        Assert(Inspect(set).Warnings.Has("no active stem on channel 2"), "Muted sole monitor lane not reported.");
        off.Mute = false; stem.Db = -60;
        Assert(Inspect(set).Warnings.Has("no active stem on channel 1"), "FOH at silent fader not reported.");
        stem.Db = -6; song.MasterDb = -60;
        Assert(Inspect(set).Warnings.Has("muted master"), "Silent master not reported.");
        song.MasterDb = 0; stem.Db = 3;
        Assert(Inspect(set).Warnings.Has("boosted above unity"), "Boosted stem not reported.");
        var hot = Set(); Add(hot, level: 1.4f);
        Assert(Inspect(hot).Warnings.Has("0 dBFS"), "Floating WAV samples above full scale not reported.");
        var silence = Set(); Add(silence, level: 0);
        Assert(Inspect(silence).Warnings.Has("only silence"), "Silent WAV not reported.");
        var stereo = Set(48000);
        var pair = Add(stereo, "Polarity", input: 2, level: .2f, right: -.2f);
        var cancel = Inspect(stereo);
        Assert(cancel.Warnings.Has("mono downmix") && cancel.Warnings.Has("no audible send"), "Anti-phase mono cancellation was missed.");
        pair.Stereo = true;
        Assert(Inspect(stereo).Warnings.Count == 0, "The stereo pair itself must not be marked silent.");
        var panned = Set();
        var oneSide = Add(panned, pair: true, input: 2, right: 0); oneSide.Pan = 1;
        Assert(Inspect(panned).Warnings.Has("silent on this route"), "A pan into the silent side needs review.");
        var lengths = Set();
        Add(lengths, "Short", frames: 2047);
        Add(lengths, "Long", frames: 2049);
        var sizes = Inspect(lengths);
        Assert(sizes.Warnings.Has("shorter") && sizes.Warnings.Has("Long"), "Duration mismatch warnings missing.");
    }

    static void Integrity()
    {
        var set = Set();
        var source = Add(set);
        var otherSong = new Song { Title = "Set closer", Frames = 2048 };
        set.Songs.Add(otherSong);
        Repeat(source, otherSong, "Reused", 2);
        var other = Add(set, "Second pulse", level: .35f, song: otherSong);
        var first = PathFor(set, source);
        var second = PathFor(set, other);
        var original = File.ReadAllBytes(first);
        var result = Inspect(set);
        Assert(result.UniqueFiles == 2 && result.AudioBytes == original.Length + new FileInfo(second).Length,
            "Deduplication or byte count was wrong.");
        library.Save(set);
        byte[] saved = File.ReadAllBytes(Path.Combine(library.Root, set.Id, "set.json"));
        var snapshot = JsonSerializer.Serialize(set);

        void Damaged(Action distort)
        {
            distort();
            var report = Inspect(set);
            Assert(report.Errors.Has("Soundcheck") && report.Errors.Has("Reused") && report.Errors.Has("Set closer"),
                "A bad shared asset should identify every affected song and stem.");
            Assert(report.Errors.Count == 2 && report.UniqueFiles == 1 && report.AudioBytes == new FileInfo(second).Length,
                "Verification continued using damaged bytes or failed to check the other asset.");
            Assert(!report.Errors.Any(line => line.Contains(library.Root)), "Error exposed a storage path.");
            Assert(!File.Exists(first) || !File.ReadAllBytes(first).SequenceEqual(original), "Review modified damaged media.");
            File.WriteAllBytes(first, original);
        }

        Damaged(() => File.WriteAllBytes(first, original[..^1]));
        Damaged(() => File.WriteAllBytes(first, [..original, 1]));
        Damaged(() => { var corrupt = original.ToArray(); corrupt[^3] ^= 1; File.WriteAllBytes(first, corrupt); });
        Damaged(() => { var corrupt = original.ToArray(); corrupt[0] = 0; File.WriteAllBytes(first, corrupt); });
        Damaged(() => { var corrupt = original.ToArray(); BitConverter.GetBytes(float.NaN).CopyTo(corrupt, 58); File.WriteAllBytes(first, corrupt); });
        Damaged(() => { var corrupt = original.ToArray(); BitConverter.GetBytes(16.5f).CopyTo(corrupt, 58); File.WriteAllBytes(first, corrupt); });
        Damaged(() => File.Delete(first));

        using (var owner = File.Open(first, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var locked = Inspect(set);
            Assert(locked.Errors.Count == 2 && locked.Errors.Has("could not be read"), "Exclusive file lock was ignored.");
        }

        Assert(Inspect(set).Errors.Count == 0, "Restored media should be revalidated on the next inspection.");
        Assert(snapshot == JsonSerializer.Serialize(set), "Inspection modified the live input set.");
        Assert(saved.SequenceEqual(File.ReadAllBytes(Path.Combine(library.Root, set.Id, "set.json"))), "Inspection modified the saved set.");
        Assert(original.SequenceEqual(File.ReadAllBytes(first)), "Inspection modified the restored media.");
    }

    static void SoundcheckTest()
    {
        var rehearsal = Soundcheck.Create(library);
        var report = Inspect(rehearsal);
        Assert(report.Errors.Count == 0 && report.Warnings.Count == 0 && !report.SharedGuide, "Initial two-channel routing should be isolated.");
        Assert(report.UniqueFiles == 6 && report.AudioBytes == 6 * (58 + 60 * 48000 * sizeof(float)), "Synthetic package assets counted incorrectly.");
        Assert(Inspect(rehearsal, 1).Errors.Count > 0 && Inspect(rehearsal, 32).Errors.Count == 0, "Unsupported mono endpoint was not distinguished.");
        var reviewed = library.Open(rehearsal.Id);
        var before = JsonSerializer.Serialize(reviewed);
        var archive = Path.Combine(scratch, "Rehearsal.paxtrack");
        library.Export(reviewed, archive);
        var moved = library.Import(archive);
        var restored = Inspect(moved);
        Assert(restored.Errors.Count == 0 && restored.Warnings.Count == 0 && restored.AudioBytes == report.AudioBytes,
            "A portable set lost preflight integrity.");
        Assert(before == JsonSerializer.Serialize(reviewed), "Portable review modified the loaded set.");
        Console.WriteLine($"       Synthetic first run and archive round-trip   {report.UniqueFiles} unique WAV files   {report.AudioBytes:N0} bytes");
    }

    static void MemoryBudget()
    {
        var set = Set(48000);
        var song = set.Songs[0];
        Assert(ShowCheck.PreparationBytes(song) == 0 && ShowCheck.PreparationProblem(song) == null, "A click-only song should not carry a stem budget.");
        var stem = Add(set, input: 2);
        const long source = 48000 * 2 * sizeof(float), wave = 375 * sizeof(float);
        Assert(ShowCheck.PreparationBytes(song) == source * 3 + wave, "Stereo envelope or decode reserve is incorrect.");
        Repeat(stem, song, "Guide", 2, false, "Guide");
        Assert(ShowCheck.PreparationBytes(song) == source * 3 + wave, "A shared source should be budgeted once at unity pitch.");
        song.Semitones = 3;
        Assert(ShowCheck.PreparationBytes(song) == source * 4 + wave * 2, "An independently pitched source requires a distinct decoded buffer.");
        song.Tempo = .8;
        Assert(ShowCheck.PreparationBytes(song) == source * 2 + 60000 * 2 * sizeof(float) * 2 + wave * 2, "Slower playback needs additional PCM headroom.");
        song.Tempo = 1.2;
        Assert(ShowCheck.PreparationBytes(song) == source * 2 + 40000 * 2 * sizeof(float) * 2 + wave * 2, "Faster playback must use the processed length.");
        var oversized = Set(SetRules.MaxFrames);
        var target = oversized.Songs[0];
        target.Title = "Large song";
        for (int i = 0; i < 12; i++)
        {
            // Metadata only. A blocked set does not require allocating several GiB of audio.
            target.Stems.Add(new Stem { Name = $"Test {i + 1}", Channels = 2, Frames = target.Frames, File = $"Audio/{i:x64}.wav" });
        }
        Assert(ShowCheck.PreparationBytes(target) > (6L << 30), "Large set estimate wrapped.");
        Assert(ShowCheck.PreparationProblem(target)?.Contains("Large song") == true, "Over-budget song must be identified.");
        Assert(Inspect(oversized).Errors.Has("shorter stems"), "Set review did not check large songs.");
    }

    static void StreamTest()
    {
        const int frames = 24 * 1024 * 1024;
        var set = Set(frames);
        var stem = Add(set);
        for (int i = 1; i <= 16; i++)
        {
            var song = new Song { Title = $"Test {i}", Frames = frames };
            set.Songs.Add(song);
            for (int j = 0; j < 24; j++) Repeat(stem, song, $"Pulse {j + 1}", j + 1, false, j == 23 ? "Guide" : "Music");
        }

        using var stopped = new CancellationTokenSource();
        stopped.Cancel();
        ExpectCancel(() => ShowCheck.Inspect(set, library, 32, stopped.Token), stopped.Token);

        long bytesBefore = GC.GetAllocatedBytesForCurrentThread();
        var sw = Stopwatch.StartNew();
        var report = Inspect(set, 32);
        sw.Stop();
        long allocated = GC.GetAllocatedBytesForCurrentThread() - bytesBefore;
        Assert(report.UniqueFiles == 1 && report.AudioBytes == 58L + frames * sizeof(float), "The same asset must be read only once per inspection.");
        Assert(report.Errors.Count == 0 && report.Warnings.Count == 0 && !report.SharedGuide, "Large valid set failed.");
        Assert(allocated < 8 * 1024 * 1024, "A single streaming review allocated an excessive amount.");
        Console.WriteLine($"       {set.Songs.Count} songs   {set.Songs.Sum(s => s.Stems.Count)} references   {report.AudioBytes:N0} unique bytes");
        Console.WriteLine($"       Stream review   {sw.Elapsed.TotalMilliseconds:F2} ms   {allocated:N0} managed bytes on scanning thread");

        // Inspect synchronously with a cancellation scheduled well before the whole file should finish.
        using var stopMidway = new CancellationTokenSource();
        sw.Restart();
        stopMidway.CancelAfter(5);
        ExpectCancel(() => ShowCheck.Inspect(set, library, 32, stopMidway.Token), stopMidway.Token);
        sw.Stop();
        using var exclusive = File.Open(PathFor(set, stem), FileMode.Open, FileAccess.Read, FileShare.None);
        Assert(exclusive.Length == report.AudioBytes, "Cancellation left an asset open or altered.");
        Console.WriteLine($"       Cancel after 5 ms   returned after {sw.Elapsed.TotalMilliseconds:F2} ms   exclusive reopen succeeded");
    }

    public static int Main()
    {
        var here = LocalFiles.LocalPath(Environment.CurrentDirectory);
        if (!File.Exists(Path.Combine(here, "Tests", "Preflight", "Preflight.csproj")))
            throw new IOException("Run from the PaxTrack source root.");
        string parent = LocalFiles.Folder(LocalFiles.LocalPath(Path.Combine(here, "Tests", "Preflight", "Scratch")));
        string runId = Guid.NewGuid().ToString("N");
        scratch = LocalFiles.Folder(Path.Combine(parent, runId));
        string marker = Path.Combine(scratch, ".test-owner");
        File.WriteAllText(marker, runId);
        var sw = Stopwatch.StartNew();
        try
        {
            Console.WriteLine($"PaxTrack preflight checks   {DateTimeOffset.UtcNow:O}");
            Console.WriteLine($".NET {Environment.Version}   {System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture}");
            Console.WriteLine("Local synthetic pulses and silence only. No hardware adapter linked.");
            library = new SetLibrary(Path.Combine(scratch, "Sets"));
            Group("Set, metadata, asset reference and marker validation", Metadata);
            Group("Channel limits 1–32, disabled sends and click routing", Routes);
            Group("Per-song guide isolation, stereo pair overlap and count-in", Isolation);
            Group("Seeded routing agreement with live desk across 256 mixes", RouteMatrix);
            Group("Solo, mute, levels, silent outputs, phase cancellation and pan", Levels);
            Group("Corrupt, truncated, missing, locked and shared files", Integrity);
            Group("First-run rehearsal and complete portable backup", SoundcheckTest);
            Group("Shared preparation budget, pitch, tempo and PCM safety limits", MemoryBudget);
            Group("Streaming memory, deduplication, cancellation and handle release", StreamTest);
            Console.WriteLine($"PASS   {groups} groups   {checks} assertions   {sw.Elapsed.TotalSeconds:F3} s");
            return 0;
        }
        catch (Exception ex)
        {
            Console.WriteLine($"FAIL after {groups} groups and {checks} checks. {ex}");
            return 1;
        }
        finally
        {
            // Remove only this process's unique test sandbox, after checking its
            // absolute path, owner token and lack of links throughout the tree.
            var full = LocalFiles.LocalPath(scratch);
            if (Path.GetDirectoryName(full) == parent && Path.GetFileName(full) == runId &&
                File.ReadAllText(marker) == runId &&
                !Directory.EnumerateFileSystemEntries(full, "*", SearchOption.AllDirectories)
                    .Any(p => (File.GetAttributes(p) & FileAttributes.ReparsePoint) != 0))
                Directory.Delete(full, recursive: true);
        }
    }
}

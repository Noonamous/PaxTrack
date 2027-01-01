using PaxTrack;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

internal static partial class LibraryTests
{
    static string scratch = "";
    static int passed;
    static int checks;
    static readonly string TestHome = FindHome();

    static string FindHome()
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder != null)
        {
            if (folder.Name == "Library" && folder.Parent?.Name == "Tests" &&
                File.Exists(Path.Combine(folder.FullName, "Library.csproj"))) return folder.FullName;
            folder = folder.Parent;
        }
        throw new InvalidOperationException("Run tests from their own build folder.");
    }

    static string At(params string[] parts) => Path.Combine(scratch, Path.Combine(parts));
    static void Check(bool valid, string message)
    {
        checks++;
        if (!valid) throw new Exception(message);
    }

    static void Refuse(Action action, string reason)
    {
        try { action(); }
        catch (Exception e) when (e is InvalidDataException or IOException or NotSupportedException or UnauthorizedAccessException)
        {
            checks++;
            return;
        }
        throw new Exception("Unexpected success for " + reason);
    }

    static void Test(string title, Action test)
    {
        var time = Stopwatch.StartNew();
        test();
        Console.WriteLine($"PASS  {title}  ({time.Elapsed.TotalMilliseconds:N1} ms)");
        passed++;
    }

    static bool Owned(string directory)
    {
        string canonical = Path.GetFullPath(directory);
        return Path.GetDirectoryName(canonical) == TestHome && Path.GetFileName(canonical).StartsWith("Run-") &&
               Guid.TryParseExact(Path.GetFileName(canonical)[4..], "N", out _) &&
               (File.GetAttributes(canonical) & FileAttributes.ReparsePoint) == 0;
    }

    static int Main(string[] args)
    {
        if (args is ["--interrupt-save", var run, var id])
        {
            if (!Owned(run) || !SetRules.IsId(id)) return 7;
            scratch = run;
            return InterruptedWriter(id);
        }
        scratch = Path.Combine(TestHome, "Run-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(scratch);
        var time = Stopwatch.StartNew();
        try
        {
            Console.WriteLine($"PaxTrack library  /  {DateTime.UtcNow:O}  /  .NET {Environment.Version}  /  {Environment.OSVersion}");
            Console.WriteLine("Generated test tones, silence and pulses only. Local files only. No audio endpoint or real recording.");
            if (args is ["--codecs"])
            {
                Test("Windows Media Foundation file decoders", Compressed);
                return 0;
            }
            Test("PCM and float WAV, extensible headers, metadata padding and stereo order", WaveFormats);
            Test("Resampling, alias rejection, pulse alignment and exact frame counts", Conversion);
            Test("Truncated files, bad headers, unsupported channels and non-finite PCM", CorruptAudio);
            Test("Saved set, duplicate audio, source independence and rolling revisions", SavedSet);
            Test("Structural validation and stale writer protection", InvalidEdits);
            Test("Damaged current document, missing document and failed recovery reporting", Recovery);
            Test("Forced process exit during actual Save, restart with a complete revision", Crash);
            Test("Portable copies, manifest and audio verification, isolation and conflict handling", Packages);
            Test("ZIP path validation, missing/duplicate entries, tampering and rollback", InvalidPackages);
            Test("Transfer progress, cancellation and rollback", CancelTransfers);
            Test("Versioned metadata, concurrent saves and ZIP64 directory compatibility", Interoperability);
            Test("Large service, reopening, copy and exact PCM integrity", Service);
            Test("Windows Media Foundation file decoders", Compressed);
            Console.WriteLine($"PASS  {passed} test groups, {checks} checks in {time.Elapsed.TotalSeconds:N2} s");
            return 0;
        }
        catch (Exception e)
        {
            Console.Error.WriteLine($"FAIL after {passed} groups and {checks} checks");
            Console.Error.WriteLine(e);
            return 1;
        }
        finally
        {
            if (Owned(scratch)) Directory.Delete(scratch, recursive: true);
        }
    }

    static TrackSet Basic()
    {
        var song = new Song
        {
            Title = "Sound check",
            Frames = Clock.Frames(90),
            Bpm = 112.5, BeatsPerBar = 3, Key = "", Tempo = 1.05, Semitones = -1,
            Click = true, CountIn = 2, ClickOutput = 6, ClickDb = -20,
            Sections =
            [
                new Section { Name = "Opening", Start = 0, Cue = "Watch the director" },
                new Section { Name = "Wait", Start = Clock.Frames(30), Cue = "Hold for a cue" },
                new Section { Name = "Finish", Start = Clock.Frames(60) }
            ]
        };
        song.Arrangement = [
            new Step { SectionId = song.Sections[0].Id },
            new Step { SectionId = song.Sections[1].Id, Repeats = 2 },
            new Step { SectionId = song.Sections[2].Id }
        ];
        return new TrackSet { Name = "Rehearsal – 09:30", Songs = [song], SelectedSongId = song.Id, Notes = "Front desk\nNo PA" };
    }

    static TrackSet Populated(SetLibrary shelf)
    {
        TrackSet set = Basic();
        var stereo = Tone(48000, 48000, 2);
        var guide = new Pcm(new float[48000], 1);
        guide.Data[20] = .25f;
        var main = new Stem { Name = "Test stereo", Pan = -.3, Db = -7, Solo = true };
        var monitor = new Stem { Name = "Silent guide", Role = "Guide", Output = 5, Stereo = false, Mute = true };
        shelf.PutWave(set, main, stereo);
        shelf.PutWave(set, monitor, guide);
        set.Songs[0].Stems.AddRange([main, monitor]);
        return set;
    }

    static void SavedSet()
    {
        var shelf = new SetLibrary(At("saved"));
        TrackSet set = Basic();
        string original = At("Local test pulse.wav");
        File.WriteAllBytes(original, Wave(44100, 44100, 1, 24, false, true));
        byte[] source = File.ReadAllBytes(original);
        Stem stem = shelf.ImportStem(set, original);
        Stem duplicate = shelf.ImportStem(set, original);
        Check(source.AsSpan().SequenceEqual(File.ReadAllBytes(original)), "Source changed");
        Check(stem.Name == "Local test pulse" && stem.Channels == 1 && stem.Frames == 48000, "Source metadata");
        Check(stem.File == duplicate.File && stem.Id != duplicate.Id, "Repeated import was not deduplicated");
        Check(!stem.File.Contains(scratch) && stem.File.StartsWith("Audio/"), "Absolute saved path");
        set.Songs[0].Stems.AddRange([stem, duplicate]);
        shelf.Save(set);
        File.Delete(original);
        var reopened = new SetLibrary(shelf.Root);
        var actual = reopened.Open(set.Id);
        Check(JsonSerializer.Serialize(actual) == JsonSerializer.Serialize(set), "Set roundtrip");
        Check(reopened.Decode(actual, stem).Frames == 48000, "Lost source file affected managed audio");
        Check(WaveDecoder.Read(At("saved", set.Id, stem.File)).Data.AsSpan().SequenceEqual(shelf.Decode(set, stem).Data), "Canonical WAV not readable");
        Check(reopened.List().Single() is { SongCount: 1, Error: null, Recovered: false }, "List metadata");
        for (int i = 1; i <= 18; i++)
        {
            actual.Name = $"Set {i}";
            reopened.Save(actual);
        }
        string history = At("saved", set.Id, "Backups");
        Check(Directory.GetFiles(history).Length == 12, "History cap");
        var names = Directory.GetFiles(history);
        for (int i = 0; i < 5; i++) reopened.Save(actual);
        Check(names.SequenceEqual(Directory.GetFiles(history)), "Unchanged autosave rotated history");
        Check(reopened.RestorePrevious(actual.Id).Name == "Set 17", "Restore previous did not persist");
        Check(new SetLibrary(shelf.Root).Open(actual.Id).Name == "Set 17", "Restored data lost on restart");
        Check(reopened.RestorePrevious(actual.Id).Name == "Set 18", "Restore undo");
    }

    static void InvalidEdits()
    {
        var a = new SetLibrary(At("stale"));
        var b = new SetLibrary(a.Root);
        TrackSet set = Basic();
        a.Save(set);
        TrackSet stale = b.Open(set.Id);
        set.Name = "Latest revision";
        a.Save(set);
        stale.Name = "Old writer";
        Refuse(() => b.Save(stale), "stale save");
        Refuse(() => b.RestorePrevious(stale.Id), "stale restore");
        Refuse(() => new SetLibrary(a.Root).Save(stale), "unopened replacement");
        Refuse(() => b.Open(@"..\test"), "invalid identifier");
        var copy = b.Open(set.Id);
        Check(copy.Name == "Latest revision", "Stale writer overwrote metadata");
        var song = copy.Songs[0];
        song.MasterDb = 1;
        Refuse(() => b.Save(copy), "positive master gain");
        song.MasterDb = -6;
        song.Bpm = double.NaN;
        Refuse(() => b.Save(copy), "NaN BPM");
        song.Bpm = 112.5;
        song.Sections[1].Start = 0;
        Refuse(() => b.Save(copy), "overlapping section");
        song.Sections[1].Start = 100;
        song.Arrangement[0].Repeats = 33;
        Refuse(() => b.Save(copy), "invalid repeats");
        song.Arrangement[0].Repeats = 3;
        song.Arrangement[0].SectionId = Guid.NewGuid().ToString("N");
        Refuse(() => b.Save(copy), "missing section");
        song.Arrangement.Clear();
        song.Stems.Add(new Stem { File = "../out.wav", Channels = 1, Frames = 512 });
        Refuse(() => b.Save(copy), "path traversal");
        Refuse(() => b.Decode(copy, song.Stems[0]), "unsafe decode reference");
        song.Stems.Clear();
        song.Sections.Add(null!);
        Refuse(() => b.Save(copy), "null section");
        Check(a.Open(set.Id).Name == "Latest revision", "Bad edit changed current data");

        string live = At("stale", set.Id, "set.json");
        File.WriteAllText(live, File.ReadAllText(live).Replace("paxtrack.set/1", "paxtrack.set/2"));
        Refuse(() => a.Open(set.Id), "newer set format");
        Refuse(() => a.Save(set), "replacement of unsupported set");
        Check(a.List().Single().Error != null, "Newer format hidden");
    }

    static void Recovery()
    {
        var shelf = new SetLibrary(At("recovery"));
        var set = Basic();
        shelf.Save(set);
        string live = At("recovery", set.Id, "set.json");
        File.WriteAllText(live, "broken");
        Check(shelf.List().Single().Recovered, "First-save backup unavailable");
        TrackSet recovered = shelf.Open(set.Id);
        Check(recovered.Name == set.Name && !string.IsNullOrWhiteSpace(shelf.LastRecovery), "No recovery notice");
        recovered.Name = "Recovered";
        shelf.Save(recovered);
        recovered.Name = "More recent";
        shelf.Save(recovered);
        string validJson = File.ReadAllText(live);
        File.WriteAllText(live, validJson.Replace("More recent", "Forged title"));
        Check(shelf.Open(set.Id).Name == "Recovered", "Undetected valid-JSON corruption");
        File.Delete(live);
        Check(shelf.Open(set.Id).Name == "Recovered", "Missing current document");
        foreach (var file in Directory.GetFiles(At("recovery", set.Id, "Backups"))) File.WriteAllText(file, "{");
        Check(!string.IsNullOrWhiteSpace(shelf.List().Single().Error), "Unrecoverable set was hidden");
        Refuse(() => shelf.Open(set.Id), "no valid backup");
    }
}

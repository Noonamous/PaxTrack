using PaxTrack;
using System.Diagnostics;
using System.IO.Compression;
using System.Text;
using System.Text.Json;

internal static partial class LibraryTests
{
    static int InterruptedWriter(string id)
    {
        var shelf = new SetLibrary(At("crash"));
        var set = shelf.Open(id);
        set.Name = "Committed before interruption";
        shelf.Save(set);
        string directory = Path.Combine(shelf.Root, id);
        using var watcher = new FileSystemWatcher(directory, "*.pending") { NotifyFilter = NotifyFilters.FileName };
        watcher.Created += (_, _) => Environment.Exit(83);
        watcher.EnableRaisingEvents = true;
        string pad = new string('x', 64000);
        for (int i = 0; i < 24; i++) set.Songs.Add(new Song { Notes = pad });
        for (int i = 0; i < 20; i++)
        {
            set.Name = "Complete candidate " + i;
            shelf.Save(set);
        }
        return 9;
    }

    static void Crash()
    {
        var shelf = new SetLibrary(At("crash"));
        var original = Populated(shelf);
        shelf.Save(original);
        var start = new ProcessStartInfo
        {
            FileName = Environment.ProcessPath!,
            UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = TestHome
        };
        if (Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(typeof(LibraryTests).Assembly.Location);
        start.ArgumentList.Add("--interrupt-save");
        start.ArgumentList.Add(scratch);
        start.ArgumentList.Add(original.Id);
        using var process = Process.Start(start) ?? throw new Exception("No test child");
        if (!process.WaitForExit(30000)) throw new Exception("Save interruption child timed out");
        Check(process.ExitCode == 83, $"Child did not exit from a save event (exit {process.ExitCode})");
        var restart = new SetLibrary(At("crash"));
        var recovered = restart.Open(original.Id);
        Check((recovered.Name == "Committed before interruption" && recovered.Songs.Count == 1) ||
              (recovered.Name.StartsWith("Complete candidate") && recovered.Songs.Count == 25), "Torn or lost committed snapshot");
        Check(restart.Decode(recovered, recovered.Songs[0].Stems[0]).Frames == 48000, "Missing audio after interruption");
        Console.WriteLine($"      Child exit {process.ExitCode} after .pending creation. Restart found {recovered.Songs.Count} complete song record(s).");
        recovered.Name = "After restart";
        restart.Save(recovered);
        Check(restart.Open(recovered.Id).Name == recovered.Name, "Could not save after interruption");
    }

    static void Packages()
    {
        var shelf = new SetLibrary(At("packages"));
        var set = Populated(shelf);
        shelf.Save(set);
        string archive = At("Portable backup.paxtrack");
        shelf.Export(set, archive);
        var check = File.ReadAllBytes(archive);
        Refuse(() => shelf.Export(set, archive), "export overwrite");
        Check(File.ReadAllBytes(archive).AsSpan().SequenceEqual(check), "Backup overwritten");
        using (var zip = ZipFile.OpenRead(archive))
        {
            Check(zip.Entries.Count == 3, "Archive should include current manifest and two assets only");
            Check(!zip.Entries.Any(e => e.FullName.Contains("Backups") || e.FullName.Contains("writer")), "Internal files leaked");
            using var doc = new StreamReader(zip.GetEntry("set.json")!.Open());
            string text = doc.ReadToEnd();
            Check(!text.Contains("D:\\") && !text.Contains("C:\\") && !text.Contains("Armed"), "Local paths or output authority leaked");
        }
        var other = new SetLibrary(At("restored"));
        var first = other.Import(archive);
        var second = other.Import(archive);
        Check(first.Id != set.Id && first.Id != second.Id && other.List().Count == 2, "Duplicate backup replaced previous set");
        var restored = other.Open(first.Id);
        restored.Id = set.Id;
        Check(JsonSerializer.Serialize(restored) == JsonSerializer.Serialize(set), "Archive metadata changed");
        foreach (var stem in first.Songs[0].Stems)
            Check(other.Decode(first, stem).Data.AsSpan().SequenceEqual(shelf.Decode(set, stem).Data), "Archive audio changed");
        var broken = first.Songs[0].Stems[0];
        string path = Path.Combine(other.Root, first.Id, broken.File);
        using (var edit = new FileStream(path, FileMode.Open, FileAccess.ReadWrite)) { edit.Position = 128; edit.WriteByte(34); }
        Refuse(() => other.Decode(first, broken), "damaged managed media playback");
        Refuse(() => other.Export(first, At("incomplete.paxtrack")), "damaged export");
        Check(!File.Exists(At("incomplete.paxtrack")), "Published a partial archive");
        byte[] damaged = File.ReadAllBytes(path);
        other.PutWave(first, broken, shelf.Decode(set, broken));
        Check(other.Decode(first, broken).Data.AsSpan().SequenceEqual(shelf.Decode(set, broken).Data),
              "Reimport did not repair a known asset");
        string quarantine = Directory.GetFiles(Path.Combine(other.Root, first.Id, "Audio"), ".damaged-*.bin").Single();
        Check(File.ReadAllBytes(quarantine).AsSpan().SequenceEqual(damaged), "Damaged bytes were lost during reimport");
        File.Delete(path);
        Refuse(() => other.Decode(first, broken), "missing asset");
        Check(other.Open(first.Id).Songs.Count == 1, "Metadata unavailable after media loss");
        Check(other.Decode(second, broken).Frames == 48000, "Shared media between two independently restored sets");
    }

    static void InvalidPackages()
    {
        var shelf = new SetLibrary(At("invalid"));
        var set = Populated(shelf);
        shelf.Save(set);
        string archive = At("valid.paxtrack");
        shelf.Export(set, archive);
        var destination = new SetLibrary(At("import-target"));
        string sentinel = At("outside.wav");
        File.WriteAllText(sentinel, "preserve");
        string first = set.Songs[0].Stems[0].File;
        void Reject(string name, Action<ZipArchive> change)
        {
            string candidate = At("test.paxtrack");
            File.Copy(archive, candidate, overwrite: true);
            using (var zip = ZipFile.Open(candidate, ZipArchiveMode.Update)) change(zip);
            Refuse(() => destination.Import(candidate), name);
            Check(destination.List().Count == 0 && !Directory.EnumerateFileSystemEntries(destination.Root).Any(), "Published or leaked a partial set");
            Check(File.ReadAllText(sentinel) == "preserve", "Changed a file outside the import folder");
        }
        foreach (string name in new[] { "../outside.wav", @"..\outside.wav", "/outside.wav", "set.json", first, "Audio/stream:side", "Set.json" })
            Reject(name, zip => zip.CreateEntry(name));
        Reject("missing audio", zip => zip.GetEntry(first)!.Delete());
        Reject("short audio", zip => { zip.GetEntry(first)!.Delete(); zip.CreateEntry(first); });
        Reject("unexpected bytes", zip =>
        {
            using var edit = zip.GetEntry(first)!.Open();
            edit.Position = 128;
            edit.WriteByte(34);
        });
        Reject("tampered manifest", zip =>
        {
            using var edit = zip.GetEntry("set.json")!.Open();
            edit.Position = 44;
            edit.WriteByte((byte)'?');
        });
        Reject("oversized manifest", zip =>
        {
            using var edit = zip.GetEntry("set.json")!.Open();
            edit.SetLength(SetRules.MaxManifest + 1);
        });
        var bytes = File.ReadAllBytes(archive);
        File.WriteAllBytes(At("truncated.paxtrack"), bytes[..^1]);
        Refuse(() => destination.Import(At("truncated.paxtrack")), "truncated ZIP");
        Check(destination.List().Count == 0, "Partial import in list");
    }

    static void Service()
    {
        var shelf = new SetLibrary(At("service"));
        var set = new TrackSet { Name = "Sunday soundcheck" };
        const int count = 10, duration = 180;
        // Four run-throughs of the same 10 pulse stems. Reuse the assets to exercise
        // content addressing without shipping hundreds of megabytes of fixtures.
        var pulse = new Pcm(new float[Clock.Rate * duration], 1);
        var template = new List<Stem>();
        for (int i = 0; i < count; i++)
        {
            pulse.Data[100 + i] = (i + 1) * .01f;
            pulse.Data[^100] = .05f;
            var stem = new Stem { Name = $"Check {i + 1}", Output = 1 + i % 8, Stereo = false };
            shelf.PutWave(set, stem, pulse);
            template.Add(stem);
        }
        for (int run = 0; run < 4; run++)
        {
            var song = Basic().Songs[0];
            song.Title = $"Run-through {run + 1}";
            song.Frames = Clock.Frames(duration);
            song.Stems = JsonSerializer.Deserialize<List<Stem>>(JsonSerializer.Serialize(template))!;
            song.Stems[run].Mute = true;
            set.Songs.Add(song);
        }
        set.SelectedSongId = set.Songs[2].Id;
        shelf.Save(set);
        string session = At("service.paxtrack");
        shelf.Export(set, session);
        var portable = new SetLibrary(At("service-copy"));
        var copy = portable.Import(session);
        Check(Directory.GetFiles(Path.Combine(portable.Root, copy.Id, "Audio")).Length == count, "Deduplication failed");
        var reopen = new SetLibrary(portable.Root).Open(copy.Id);
        Check(reopen.SelectedSongId == reopen.Songs[2].Id && reopen.Songs[3].Stems[3].Mute, "Selection or mix recall");
        GC.Collect();
        var watch = Stopwatch.StartNew();
        for (int i = 0; i < count; i++)
        {
            var audio = portable.Decode(reopen, reopen.Songs[0].Stems[i]);
            Check(audio.Frames == duration * Clock.Rate && audio.Data[100 + i] == (i + 1) * .01f && audio.Data[^100] == .05f,
                  "Pulse integrity");
        }
        Console.WriteLine($"      4 × {count} mono × {duration} s. {count * duration * Clock.Rate * 4 / 1e6:F2} MB unique PCM. Checked reopen {watch.Elapsed.TotalSeconds:F3} s.");
    }
}

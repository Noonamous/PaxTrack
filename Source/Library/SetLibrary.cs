using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace PaxTrack;

public sealed record SetInfo(string Id, string Name, int SongCount, DateTime SavedUtc, bool Recovered, string? Error = null);

/// <summary>Durable local set library. Save is used for manual saves and autosaves.</summary>
public sealed partial class SetLibrary
{
    const string Current = "set.json";
    const int KeepHistory = 12;
    readonly object gate = new();
    readonly Dictionary<string, string> observed = new(StringComparer.Ordinal);
    public string Root { get; }
    public string? LastRecovery { get; private set; }
    public const string AudioFilter =
        "Audio stems|*.wav;*.wave;*.flac;*.mp3;*.m4a;*.aac;*.wma|Wave audio|*.wav;*.wave|Windows audio codecs|*.flac;*.mp3;*.m4a;*.aac;*.wma";

    public SetLibrary(string root)
    {
        Root = LocalFiles.Folder(LocalFiles.LocalPath(root));
    }

    string DirectoryFor(string id) =>
        LocalFiles.CheckNode(Path.Combine(LocalFiles.CheckNode(Root), SetRules.Id(id)));

    static bool Recoverable(Exception e) => e is InvalidDataException or IOException or UnauthorizedAccessException;

    static string NewBackup(string folder) => Path.Combine(folder, $"{DateTime.UtcNow.Ticks:D19}-{Guid.NewGuid():N}.json");

    static string[] Backups(string directory)
    {
        string folder = LocalFiles.CheckNode(Path.Combine(directory, "Backups"));
        if (!Directory.Exists(folder)) return [];
        return Directory.EnumerateFiles(folder, "*.json")
            .Where(path =>
            {
                string file = Path.GetFileNameWithoutExtension(path);
                return file.Length == 52 && file[19] == '-' && file.AsSpan(0, 19).IndexOfAnyExcept("0123456789") < 0 &&
                       SetRules.IsId(file[20..]);
            })
            .OrderByDescending(path => path, StringComparer.Ordinal)
            .ToArray();
    }

    // Compare the bytes we actually opened, including a damaged current file.
    // This prevents a different instance's later edit from being overwritten.
    static (byte[]? Bytes, string Stamp) Head(string directory)
    {
        string path = LocalFiles.CheckNode(Path.Combine(directory, Current));
        try
        {
            using var file = LocalFiles.Read(path);
            if (file.Length == 0 || file.Length > SetRules.MaxManifest)
                return (null, $"bad-size:{file.Length}:{File.GetLastWriteTimeUtc(path).Ticks}");
            var bytes = SetDocument.Read(file, file.Length);
            return (bytes, SetDocument.Digest(bytes));
        }
        catch (FileNotFoundException) { return (null, "missing"); }
    }

    static (TrackSet Set, string Stamp, DateTime Time, bool Recovered) Load(string directory, string id, bool previous)
    {
        var head = Head(directory);
        if (!previous && head.Bytes != null)
        {
            try
            {
                var set = SetDocument.Decode(head.Bytes, id);
                return (set, head.Stamp, File.GetLastWriteTimeUtc(Path.Combine(directory, Current)), false);
            }
            catch (InvalidDataException) { } // Skip damaged data only. A newer format must remain intact.
        }

        foreach (string file in Backups(directory))
        {
            try
            {
                using var input = LocalFiles.Read(file);
                var bytes = SetDocument.Read(input, input.Length);
                if (previous && SetDocument.Digest(bytes) == head.Stamp) continue;
                var set = SetDocument.Decode(bytes, id);
                return (set, head.Stamp, File.GetLastWriteTimeUtc(file), true);
            }
            catch (Exception e) when (Recoverable(e)) { }
        }
        throw new InvalidDataException(previous
            ? "No different, readable revision is available for this set."
            : "No readable revision remains. Import a portable backup to recover this set.");
    }

    public IReadOnlyList<SetInfo> List()
    {
        lock (gate)
        {
            var items = new List<SetInfo>();
            foreach (var folder in Directory.EnumerateDirectories(LocalFiles.CheckNode(Root)))
            {
                string id = Path.GetFileName(folder);
                if (!SetRules.IsId(id)) continue;
                try
                {
                    LocalFiles.CheckNode(folder);
                    // An abandoned audio import may have created an asset folder without a set.
                    if (!File.Exists(Path.Combine(folder, Current)) && !Directory.Exists(Path.Combine(folder, "Backups")) &&
                        !File.Exists(Path.Combine(folder, ".writer"))) continue;
                    var result = Load(folder, id, false);
                    items.Add(new SetInfo(id, result.Set.Name, result.Set.Songs.Count, result.Time, result.Recovered));
                }
                catch (Exception e) when (Recoverable(e) || e is NotSupportedException)
                {
                    items.Add(new SetInfo(id, "Unavailable set " + id[..8], 0, DateTime.MinValue, false, e.Message));
                }
            }
            return items.OrderByDescending(item => item.SavedUtc).ThenBy(item => item.Name).ToArray();
        }
    }

    public TrackSet Open(string id)
    {
        lock (gate)
        {
            LastRecovery = null;
            var result = Load(DirectoryFor(id), id, false);
            observed[id] = result.Stamp;
            if (result.Recovered)
                LastRecovery = $"The current set was damaged or missing. Opened the backup from {result.Time.ToLocalTime():g}.";
            return result.Set;
        }
    }

    public void Save(TrackSet set)
    {
        lock (gate)
        {
            byte[] bytes = SetDocument.Encode(set);
            string directory = LocalFiles.Folder(DirectoryFor(set.Id));
            using var lease = Writer(directory);
            var actual = Head(directory);
            if (!observed.TryGetValue(set.Id, out var expected)
                ? actual.Stamp != "missing" || Backups(directory).Length != 0
                : actual.Stamp != expected)
                throw new IOException("This set changed on disk. Reopen it or export this edit as a separate set.");
            Commit(directory, set.Id, bytes, actual.Stamp);
        }
    }

    static FileStream Writer(string folder)
    {
        string path = LocalFiles.CheckNode(Path.Combine(folder, ".writer"));
        return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
    }

    void Commit(string directory, string id, byte[] bytes, string oldStamp)
    {
        string stamp = SetDocument.Digest(bytes);
        if (stamp == oldStamp) return; // Duplicate autosaves should not consume history.
        string history = LocalFiles.Folder(Path.Combine(directory, "Backups"));
        string manifest = LocalFiles.CheckNode(Path.Combine(directory, Current));
        string pending = LocalFiles.Pending(directory);
        try
        {
            LocalFiles.WriteDurably(pending, bytes);
            if (oldStamp == "missing")
            {
                // Cover a crash during the first save as well as later replacements.
                LocalFiles.WriteDurably(NewBackup(history), bytes);
                File.Move(pending, manifest);
            }
            else
            {
                File.Replace(pending, manifest, NewBackup(history));
            }
            observed[id] = stamp;
        }
        finally { LocalFiles.Discard(pending); }
        try
        {
            foreach (string file in Backups(directory).Skip(KeepHistory)) LocalFiles.Discard(file);
        }
        catch (Exception e) when (Recoverable(e)) { } // A later commit may retry history pruning.
    }

    public TrackSet RestorePrevious(string id)
    {
        lock (gate)
        {
            LastRecovery = null;
            var folder = DirectoryFor(id);
            using var lease = Writer(folder);
            if (!observed.TryGetValue(id, out string? expected))
            {
                // Confirm that the current format is supported before replacing it.
                expected = Load(folder, id, false).Stamp;
            }
            var result = Load(folder, id, true);
            if (result.Stamp != expected) throw new IOException("The set changed on disk. Reopen it before restoring.");
            Commit(folder, id, SetDocument.Encode(result.Set), result.Stamp);
            LastRecovery = $"Restored the previous revision from {result.Time.ToLocalTime():g}.";
            return result.Set;
        }
    }

    public Stem ImportStem(TrackSet set, string file)
    {
        Pcm audio = WaveDecoder.Read(file);
        string name = Path.GetFileNameWithoutExtension(file).Trim();
        var stem = new Stem { Name = name.Length == 0 ? "Audio" : name };
        PutWave(set, stem, audio);
        return stem;
    }

    public void PutWave(TrackSet set, Stem stem, Pcm audio)
    {
        string folder = LocalFiles.Folder(DirectoryFor(set.Id));
        string assets = LocalFiles.Folder(Path.Combine(folder, "Audio"));
        string pending = LocalFiles.Pending(assets);
        try
        {
            string reference;
            using (var file = LocalFiles.Create(pending))
            {
                reference = CanonicalWave.Write(file, audio);
                file.Flush(flushToDisk: true);
            }
            var destination = LocalFiles.CheckNode(Path.Combine(folder, reference));
            try { File.Move(pending, destination); }
            catch (IOException) when (File.Exists(destination))
            {
                try
                {
                    using var existing = LocalFiles.Read(destination);
                    CanonicalWave.Transfer(existing, new Stem { File = reference, Channels = audio.Channels, Frames = audio.Frames }, null);
                }
                catch (Exception error) when (error is InvalidDataException or EndOfStreamException)
                {
                    // Reimporting the exact expected content can repair a damaged
                    // managed copy. Preserve the previous bytes for manual recovery.
                    string preserved = Path.Combine(assets, $".damaged-{Guid.NewGuid():N}.bin");
                    File.Replace(pending, LocalFiles.CheckNode(destination), preserved);
                }
            }
            stem.File = reference;
            stem.Channels = audio.Channels;
            stem.Frames = audio.Frames;
        }
        finally { LocalFiles.Discard(pending); }
    }

    static FileStream ReadAsset(string directory, Stem stem)
    {
        SetRules.Asset(stem);
        LocalFiles.CheckNode(Path.Combine(directory, "Audio"));
        return LocalFiles.Read(Path.Combine(directory, stem.File));
    }

    public Pcm Decode(TrackSet set, Stem stem)
    {
        using var file = ReadAsset(DirectoryFor(set.Id), stem);
        return CanonicalWave.Decode(file, stem);
    }
}

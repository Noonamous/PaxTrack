using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.IO.Compression;
using System.Linq;
using System.Threading;

namespace PaxTrack;

public sealed partial class SetLibrary
{
    const long MaxArchive = 64L << 30;

    static Dictionary<string, Stem> PortableAssets(TrackSet snapshot, out long total)
    {
        var assets = SetRules.Validate(snapshot);
        total = assets.Values.Sum(CanonicalWave.Size);
        if (total > MaxArchive)
            throw new InvalidDataException("This set exceeds 64 GiB of audio. Export it as smaller sets.");
        return assets;
    }

    public void Export(TrackSet set, string archivePath) => Export(set, archivePath, default);

    public void Export(TrackSet set, string archivePath, CancellationToken cancellation, IProgress<BackupProgress>? progress = null)
    {
        cancellation.ThrowIfCancellationRequested();
        var destination = LocalFiles.LocalPath(archivePath);
        if (File.Exists(destination) || Directory.Exists(destination))
            throw new IOException("Choose a different backup name. Existing files are preserved.");
        byte[] bytes = SetDocument.Encode(set);
        var snapshot = SetDocument.Decode(bytes);
        var assets = PortableAssets(snapshot, out long total);
        var meter = new BackupMeter(assets.Count, total, cancellation, progress);
        // On large sets, store PCM verbatim. This keeps export time predictable
        // and prevents an expanding DEFLATE stream from exceeding the import cap.
        var compression = total > (512L << 20) ? CompressionLevel.NoCompression : CompressionLevel.Fastest;
        string directory = DirectoryFor(snapshot.Id);
        string pending = LocalFiles.Pending(Path.GetDirectoryName(destination)!);
        try
        {
            using (var file = LocalFiles.Create(pending))
            {
                using (var archive = new ZipArchive(file, ZipArchiveMode.Create, leaveOpen: true))
                {
                    using (var manifest = archive.CreateEntry(Current, CompressionLevel.Fastest).Open())
                        manifest.Write(bytes);
                    foreach (Stem stem in assets.Values)
                    {
                        using var input = ReadAsset(directory, stem);
                        using var asset = archive.CreateEntry(stem.File, compression).Open();
                        CanonicalWave.Transfer(input, stem, asset, cancellation: cancellation, moved: meter.Advance);
                        meter.FinishFile();
                    }
                }
                if (file.Length > MaxArchive + (256L << 20))
                    throw new InvalidDataException("Backup too large. Split the set and export again.");
                cancellation.ThrowIfCancellationRequested();
                file.Flush(flushToDisk: true);
            }
            cancellation.ThrowIfCancellationRequested();
            File.Move(pending, destination);
        }
        finally { LocalFiles.Discard(pending); }
    }

    public TrackSet Import(string archivePath) => Import(archivePath, default);

    public TrackSet Import(string archivePath, CancellationToken cancellation, IProgress<BackupProgress>? progress = null)
    {
        cancellation.ThrowIfCancellationRequested();
        string source = LocalFiles.LocalPath(archivePath);
        using var file = new FileStream(source, FileMode.Open, FileAccess.Read, FileShare.Read);
        CheckDirectoryBounds(file);
        using var zip = new ZipArchive(file, ZipArchiveMode.Read);
        var entries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
        foreach (var entry in zip.Entries)
        {
            if (!entries.TryAdd(entry.FullName, entry))
                throw new InvalidDataException("The archive contains repeated entry names.");
        }
        if (!entries.Remove(Current, out var manifest))
            throw new InvalidDataException("This is not a PaxTrack set archive.");
        TrackSet set;
        using (var input = manifest.Open()) set = SetDocument.Decode(SetDocument.Read(input, manifest.Length));
        var assets = PortableAssets(set, out long total);
        if (entries.Count != assets.Count || assets.Any(kv =>
            !entries.TryGetValue(kv.Key, out var entry) || entry.Length != CanonicalWave.Size(kv.Value)))
            throw new InvalidDataException("The archive has missing, unexpected or incorrectly sized audio entries.");

        if (new DriveInfo(Path.GetPathRoot(Root)!).AvailableFreeSpace < total + (128L << 20))
            throw new IOException("Free more space on the library drive before importing this backup.");

        var meter = new BackupMeter(assets.Count, total, cancellation, progress);
        // Use names calculated from validated metadata only. Never extract a ZIP path.
        // Publish as a new set, even when the original is in this same library.
        set.Id = Guid.NewGuid().ToString("N");
        string final = DirectoryFor(set.Id);
        string stage = Path.Combine(Root, ".import-" + set.Id);
        if (Directory.Exists(stage) || File.Exists(stage) || Directory.Exists(final) || File.Exists(final))
            throw new IOException("A new set folder could not be reserved. Retry the import.");

        var created = new List<string>();
        string audio = Path.Combine(stage, "Audio");
        string backups = Path.Combine(stage, "Backups");
        bool published = false;
        try
        {
            LocalFiles.Folder(stage);
            LocalFiles.Folder(audio);
            LocalFiles.Folder(backups);
            foreach (var kv in assets)
            {
                string path = Path.Combine(stage, kv.Key);
                using var input = entries[kv.Key].Open();
                using var output = LocalFiles.Create(path);
                created.Add(path);
                CanonicalWave.Transfer(input, kv.Value, output, cancellation: cancellation, moved: meter.Advance);
                output.Flush(flushToDisk: true);
                meter.FinishFile();
            }
            byte[] stable = SetDocument.Encode(set);
            foreach (string path in new[] { Path.Combine(stage, Current), NewBackup(backups) })
            {
                created.Add(path);
                LocalFiles.WriteDurably(path, stable);
            }
            lock (gate)
            {
                LocalFiles.CheckNode(Root);
                LocalFiles.CheckNode(stage);
                cancellation.ThrowIfCancellationRequested();
                Directory.Move(stage, final);
                published = true;
                observed[set.Id] = SetDocument.Digest(stable);
                LastRecovery = null;
            }
            return set;
        }
        finally
        {
            if (!published)
            {
                foreach (string path in created) LocalFiles.Discard(path);
                foreach (string path in new[] { audio, backups, stage })
                {
                    try { Directory.Delete(LocalFiles.CheckNode(path), recursive: false); }
                    catch (Exception e) when (Recoverable(e)) { }
                }
            }
        }
    }

    // PaxTrack creates single-disk, comment-free ZIPs. Check upper bounds
    // before ZipArchive materializes its central directory in managed memory.
    static void CheckDirectoryBounds(FileStream file)
    {
        const string reason = "The set archive is incomplete or exceeds the portable format limits.";
        if (file.Length is < 22 or > MaxArchive + (256L << 20)) throw new InvalidDataException(reason);
        Span<byte> tail = stackalloc byte[22];
        long start = file.Length - tail.Length;
        file.Position = start;
        file.ReadExactly(tail);
        if (BinaryPrimitives.ReadUInt32LittleEndian(tail) != 0x06054b50 ||
            BinaryPrimitives.ReadUInt32LittleEndian(tail[4..]) != 0 ||
            BinaryPrimitives.ReadUInt16LittleEndian(tail[20..]) != 0)
            throw new InvalidDataException(reason);
        long count = BinaryPrimitives.ReadUInt16LittleEndian(tail[10..]);
        long length = BinaryPrimitives.ReadUInt32LittleEndian(tail[12..]);
        long offset = BinaryPrimitives.ReadUInt32LittleEndian(tail[16..]);
        if (offset == uint.MaxValue || length == uint.MaxValue || count == ushort.MaxValue)
        {
            // Standard ZIP64 end record and locator, with no extensible data.
            if (start < 76) throw new InvalidDataException(reason);
            start -= 76;
            Span<byte> extended = stackalloc byte[76];
            file.Position = start;
            file.ReadExactly(extended);
            if (BinaryPrimitives.ReadUInt32LittleEndian(extended) != 0x06064b50 ||
                BinaryPrimitives.ReadUInt64LittleEndian(extended[4..]) != 44 ||
                BinaryPrimitives.ReadUInt64LittleEndian(extended[16..]) != 0 ||
                BinaryPrimitives.ReadUInt32LittleEndian(extended[56..]) != 0x07064b50 ||
                BinaryPrimitives.ReadInt64LittleEndian(extended[64..]) != start ||
                BinaryPrimitives.ReadUInt32LittleEndian(extended[72..]) != 1)
                throw new InvalidDataException(reason);
            count = BinaryPrimitives.ReadInt64LittleEndian(extended[32..]);
            length = BinaryPrimitives.ReadInt64LittleEndian(extended[40..]);
            offset = BinaryPrimitives.ReadInt64LittleEndian(extended[48..]);
        }
        if (count is < 1 or > 16385 || length is < 46 or > (16L << 20) ||
            offset < 0 || offset != start - length)
            throw new InvalidDataException(reason);
        file.Position = 0;
    }
}

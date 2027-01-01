using System.Text.Json;

namespace PaxTrack;

// Derived from Source/Stage/StageFiles.cs. The file name, lease, ownership test
// and atomic replacement are the same. A private 0700 folder, a 0600 file and no
// access list take the place of the protected Windows ACL.
// No caller-supplied filename is used. The set format cannot redirect the feed.
internal sealed class StageFiles : IDisposable
{
    const int PrivateFolder = 0x1c0; // 0700
    readonly IDisk disk;
    readonly string folder;
    readonly string path;
    readonly FileStream lease;
    bool published;

    internal StageFiles(string filePath) : this(filePath, LocalFiles.Disk) { }

    internal StageFiles(string filePath, IDisk disk)
    {
        this.disk = disk;
        path = filePath;
        folder = Path.GetDirectoryName(path)!;
        string parent = Path.GetDirectoryName(folder)!;
        if (!Directory.Exists(parent)) throw new DirectoryNotFoundException("Open a local PaxTrack library first.");
        if (LocalFiles.LocalPath(parent) != parent) throw new IOException("Stage sharing cannot use a linked or offline folder.");
        var volume = disk.Volume(parent);
        if (!volume.Local || !volume.Ownership || volume.Format is not ("apfs" or "hfs"))
            throw new IOException("Stage sharing requires a local APFS or Mac OS Extended disk that uses file ownership.");
        // Never change the permissions of a folder that already exists.
        if (disk.Look(folder) == null) CreatePrivate(folder);
        ValidateFolder();
        string gate = Path.Combine(folder, "publisher-v1.lock");
        if (disk.Look(gate) is { Kind: not NodeKind.File }) throw new IOException("The stage lock must be a regular local file.");
        // The lock is held by the open file, not by its presence. Unlike Windows,
        // a crash can leave the name behind, and that must not block a new session.
        lease = Open(gate, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileOptions.DeleteOnClose);
        try
        {
            // An interrupted or previously locked publisher can leave a valid file.
            // Never let it masquerade as the first sample of new consent.
            if (CheckExisting() != null) File.Delete(path);
        }
        catch { lease.Dispose(); throw; }
    }

    static void CreatePrivate(string folder)
    {
        if (!OperatingSystem.IsMacOS()) { Directory.CreateDirectory(folder); return; }
        int error = MacNative.PaxPrivateFolder(folder);
        if (error != 0) throw MacDisk.Failure(error, folder);
    }

    static FileStream Open(string file, FileMode mode, FileAccess access, FileOptions extra = FileOptions.None)
    {
        var options = new FileStreamOptions { Mode = mode, Access = access, Share = FileShare.None, BufferSize = 1, Options = extra };
        if (!OperatingSystem.IsWindows()) options.UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite;
        return new FileStream(file, options);
    }

    void ValidateFolder()
    {
        if (disk.Look(folder) is not { Kind: NodeKind.Folder, Offline: false } node)
            throw new IOException("Stage sharing cannot use a linked or offline folder.");
        if (node.Mode != PrivateFolder || node.Owner != disk.User || disk.AccessList(folder))
            throw new UnauthorizedAccessException("The Stage folder needs private permissions for this Mac account.");
    }

    StageEnvelope? CheckExisting()
    {
        if (disk.Look(path) is not { } node) return null;
        if (node.Kind != NodeKind.File || node.Offline || node.Owner != disk.User || (node.Mode & 0x80) == 0)
            throw new IOException("The stage output must be a regular local file.");
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        if (input.Length is >= 1 and <= StageEnvelope.MaxBytes)
        {
            try
            {
                var bytes = new byte[input.Length];
                input.ReadExactly(bytes);
                var sample = JsonSerializer.Deserialize<StageEnvelope>(bytes, StageEnvelope.Json);
                if (sample is {Protocol: StageEnvelope.Name, Version: 1} && Guid.TryParseExact(sample.Session, "N", out _))
                    return sample;
            }
            catch (JsonException) { }
        }
        throw new IOException("A different file occupies the stage output path. Nothing was overwritten.");
    }

    internal void Publish(StageEnvelope snapshot, Func<bool> allowed)
    {
        ValidateFolder();
        var existing = CheckExisting();
        if (published && existing != null && existing.Session != snapshot.Session)
            throw new IOException("The stage file changed outside PaxTrack. Sharing stopped.");
        var encoded = JsonSerializer.SerializeToUtf8Bytes(snapshot, StageEnvelope.Json);
        if (encoded.Length > StageEnvelope.MaxBytes) throw new InvalidDataException("The stage cue is too large.");
        var temp = Path.Combine(folder, $".{Guid.NewGuid():N}.pending");
        bool created = false;
        try
        {
            using (var output = Open(temp, FileMode.CreateNew, FileAccess.Write))
            {
                created = true;
                output.Write(encoded);
            }
            if (!allowed()) return;
            // Same-directory rename. A receiver sees either complete generation.
            File.Move(temp, path, existing != null);
            published = true;
            created = false;
        }
        finally { if (created) File.Delete(temp); }
    }

    internal void Revoke(string session)
    {
        if (!published) return;
        if (disk.Look(folder) is not { Kind: NodeKind.Folder, Offline: false })
            throw new IOException("Stage sharing cannot use a linked or offline folder.");
        if (CheckExisting()?.Session == session) File.Delete(path);
        published = false;
    }

    public void Dispose() => lease.Dispose();
}

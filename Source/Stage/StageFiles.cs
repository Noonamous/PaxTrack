using System.IO;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;

namespace PaxTrack;

// No caller-supplied filename is used. The set format cannot redirect the feed.
internal sealed class StageFiles : IDisposable
{
    readonly string folder;
    readonly string path;
    readonly SecurityIdentifier user;
    readonly FileStream lease;
    bool published;

    internal StageFiles(string filePath)
    {
        path = filePath;
        folder = Path.GetDirectoryName(path)!;
        var parent = Directory.GetParent(folder)!;
        var root = Path.GetPathRoot(path)!;
        if (root.Length != 3 || root[1] != ':' || path.AsSpan(2).Contains(':'))
            throw new IOException("Stage sharing needs a local data folder.");
        var drive = new DriveInfo(root);
        if (drive.DriveType is not (DriveType.Fixed or DriveType.Removable) ||
            !drive.DriveFormat.Equals("NTFS", StringComparison.OrdinalIgnoreCase))
            throw new IOException("Stage sharing requires a local NTFS drive.");
        if (!parent.Exists) throw new DirectoryNotFoundException("Open a local PaxTrack library first.");
        CheckPath(parent.FullName);
        using var identity = WindowsIdentity.GetCurrent();
        user = identity.User ?? throw new UnauthorizedAccessException("A signed-in Windows user is required.");
        var acl = new DirectorySecurity();
        acl.SetOwner(user);
        acl.SetAccessRuleProtection(true, false);
        acl.AddAccessRule(new FileSystemAccessRule(user, FileSystemRights.FullControl,
            InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
        // This overload never changes the permissions of an existing directory.
        if (!Directory.Exists(folder)) new DirectoryInfo(folder).Create(acl);
        ValidateFolder();
        lease = new FileStream(Path.Combine(folder, "publisher-v1.lock"), FileMode.CreateNew,
            FileAccess.ReadWrite, FileShare.None, 1, FileOptions.DeleteOnClose);
        try
        {
            // An interrupted or previously locked publisher can leave a valid file.
            // Never let it masquerade as the first sample of new consent.
            if (CheckExisting() != null) File.Delete(path);
        }
        catch { lease.Dispose(); throw; }
    }

    static void CheckPath(string directory)
    {
        for (string? part = directory; part != null; part = Path.GetDirectoryName(part))
        {
            var attr = File.GetAttributes(part);
            if ((attr & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Offline | FileAttributes.Device))
                != FileAttributes.Directory)
                throw new IOException("Stage sharing cannot use a linked or offline folder.");
        }
    }

    void ValidateFolder()
    {
        CheckPath(folder);
        var acl = new DirectoryInfo(folder).GetAccessControl(AccessControlSections.Access | AccessControlSections.Owner);
        var rules = acl.GetAccessRules(true, true, typeof(SecurityIdentifier)).Cast<FileSystemAccessRule>();
        if (!acl.AreAccessRulesProtected || !user.Equals(acl.GetOwner(typeof(SecurityIdentifier))) ||
            !rules.Any(r => r.IdentityReference.Equals(user) && r.AccessControlType == AccessControlType.Allow &&
               r.InheritanceFlags.HasFlag(InheritanceFlags.ObjectInherit)) ||
            rules.Any(r => r.AccessControlType == AccessControlType.Allow && !r.IdentityReference.Equals(user)))
            throw new UnauthorizedAccessException("The Stage folder needs private permissions for this Windows account.");
    }

    StageEnvelope? CheckExisting()
    {
        FileAttributes attr;
        try { attr = File.GetAttributes(path); }
        catch (FileNotFoundException) { return null; }
        if ((attr & (FileAttributes.Directory | FileAttributes.ReparsePoint | FileAttributes.Offline |
            FileAttributes.Device | FileAttributes.ReadOnly)) != 0)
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
            using (var output = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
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
        CheckPath(folder);
        if (CheckExisting()?.Session == session) File.Delete(path);
        published = false;
    }

    public void Dispose() => lease.Dispose();
}

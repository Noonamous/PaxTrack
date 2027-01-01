using System.Runtime.InteropServices;
using System.Text;

namespace PaxTrack;

internal enum NodeKind { File = 1, Folder, Link, Other }
internal readonly record struct Node(NodeKind Kind, bool Offline, int Mode, uint Owner);

/// <summary>What the path rules need to know about a disk. Tests supply an in-memory one.</summary>
internal interface IDisk
{
    /// <summary>Describe an item without following it. Null when it does not exist.</summary>
    Node? Look(string path);
    (bool Local, bool Ownership, string Format) Volume(string existing);
    bool AccessList(string path);
    uint User { get; }
}

// Paths selected by an operator may refer to local disks. A saved set or ZIP
// never gets to provide a full path. Managed identifiers have a strict grammar.
// Same rules as Source/Library/LocalFiles.cs, stated for macOS volumes and links.
internal static class LocalFiles
{
    internal static readonly IDisk Disk = OperatingSystem.IsMacOS() ? new MacDisk() : new DevelopmentDisk();

    public static string LocalPath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string full = Path.GetFullPath(path);
        return OperatingSystem.IsWindows() ? DevelopmentDisk.LocalPath(full) : LocalPath(full, Disk);
    }

    // Three folders at the top of every Mac are links that macOS itself maintains.
    // Temporary files, including those handed over by other apps, live under them.
    private static readonly string[] SystemLinks = ["/tmp", "/var", "/etc"];

    internal static string LocalPath(string full, IDisk disk)
    {
        if (!full.StartsWith('/')) throw new IOException("Choose a local file or folder on this computer.");
        foreach (string link in SystemLinks)
            if (full == link || full.StartsWith(link + "/", StringComparison.Ordinal)) { full = "/private" + full; break; }

        // Inspect ancestors first so a link cannot redirect a later lookup.
        string existing = "/";
        for (int end = full.IndexOf('/', 1); ; end = full.IndexOf('/', end + 1))
        {
            string part = end < 0 ? full : full[..end];
            if (part.Length > 1)
            {
                if (disk.Look(part) is not { } node) break;
                CheckNode(node);
                existing = part;
            }
            if (end < 0) break;
        }
        if (!disk.Volume(existing).Local) throw new IOException("Choose a local file or folder on this computer.");
        return full;
    }

    private static void CheckNode(Node node)
    {
        if (node.Offline || node.Kind is NodeKind.Link or NodeKind.Other)
            throw new IOException("Use regular local files and folders. Links and offline placeholders are unsupported.");
    }

    public static string CheckNode(string path)
    {
        if (Disk.Look(path) is { } node) CheckNode(node);
        return path;
    }

    public static string Folder(string path)
    {
        CheckNode(path);
        Directory.CreateDirectory(path);
        return CheckNode(path);
    }

    public static FileStream Create(string path) =>
        new(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.SequentialScan);

    public static FileStream Read(string path) =>
        new(CheckNode(path), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 65536, FileOptions.SequentialScan);

    public static string Pending(string directory) =>
        Path.Combine(directory, "." + Guid.NewGuid().ToString("N") + ".pending");

    public static void WriteDurably(string file, ReadOnlySpan<byte> bytes)
    {
        using var stream = Create(file);
        stream.Write(bytes);
        stream.Flush(flushToDisk: true);
    }

    public static void Discard(string path)
    {
        try { File.Delete(CheckNode(path)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }
}

internal sealed unsafe class MacDisk : IDisk
{
    const int NoEntry = 2, NotFolder = 20;

    public Node? Look(string path)
    {
        int error = MacNative.PaxNode(path, out int kind, out int offline, out int mode, out uint owner, out _);
        if (error is NoEntry or NotFolder) return null;
        if (error != 0) throw Failure(error, path);
        return new Node((NodeKind)kind, offline != 0, mode, owner);
    }

    public (bool Local, bool Ownership, string Format) Volume(string existing)
    {
        byte* format = stackalloc byte[32];
        int error = MacNative.PaxVolume(existing, out int traits, format, 32);
        if (error != 0) throw Failure(error, existing);
        return ((traits & 1) != 0, (traits & 2) == 0, Marshal.PtrToStringUTF8((nint)format) ?? "");
    }

    public bool AccessList(string path) => MacNative.PaxAccessList(path) != 0;
    public uint User => MacNative.PaxUser();

    internal static Exception Failure(int error, string path)
    {
        string text = $"{Marshal.GetPInvokeErrorMessage(error)}: {path}";
        return error is 1 or 13 ? new UnauthorizedAccessException(text) : new IOException(text);
    }
}

// Lets the same app and tests run on a Windows development computer. It keeps
// the Windows path rules and assumes the private folder permissions, which only
// the Mac implementation enforces.
internal sealed class DevelopmentDisk : IDisk
{
    public uint User => 0;
    public bool AccessList(string path) => false;

    public Node? Look(string path)
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (Exception e) when (e is FileNotFoundException or DirectoryNotFoundException) { return null; }
        var kind = (attributes & FileAttributes.ReparsePoint) != 0 ? NodeKind.Link
            : (attributes & FileAttributes.Device) != 0 ? NodeKind.Other
            : (attributes & FileAttributes.Directory) != 0 ? NodeKind.Folder : NodeKind.File;
        return new Node(kind, (attributes & FileAttributes.Offline) != 0, kind == NodeKind.Folder ? 0x1c0 : 0x180, 0);
    }

    public (bool Local, bool Ownership, string Format) Volume(string existing) => (true, true, "apfs");

    internal static string LocalPath(string full)
    {
        string? drive = Path.GetPathRoot(full);
        if (drive is not { Length: 3 } || drive[1] != ':' || full.AsSpan(2).Contains(':') ||
            new DriveInfo(drive).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.CDRom or DriveType.Ram))
            throw new IOException("Choose a local file or folder on this computer.");
        var stack = new Stack<string>();
        for (string? current = full; current != null; current = Path.GetDirectoryName(current)) stack.Push(current);
        while (stack.TryPop(out string? part)) LocalFiles.CheckNode(part);
        return full;
    }
}

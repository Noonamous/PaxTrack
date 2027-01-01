using System;
using System.IO;

namespace PaxTrack;

// Paths selected by an operator may refer to local disks. A saved set or ZIP
// never gets to provide a full path. Managed identifiers have a strict grammar.
internal static class LocalFiles
{
    public static string LocalPath(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        string full = Path.GetFullPath(path);
        string? drive = Path.GetPathRoot(full);
        if (drive is not { Length: 3 } || drive[1] != ':' || full.AsSpan(2).Contains(':') ||
            new DriveInfo(drive).DriveType is not (DriveType.Fixed or DriveType.Removable or DriveType.CDRom or DriveType.Ram))
            throw new IOException("Choose a local file or folder on this computer.");
        // Inspect ancestors first so a junction cannot redirect a later lookup.
        var stack = new System.Collections.Generic.Stack<string>();
        for (string? current = full; current != null; current = Path.GetDirectoryName(current))
            stack.Push(current);
        while (stack.TryPop(out string? part)) CheckNode(part);
        return full;
    }

    public static string CheckNode(string path)
    {
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (FileNotFoundException) { return path; }
        catch (DirectoryNotFoundException) { return path; }
        if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Device | FileAttributes.Offline)) != 0)
            throw new IOException("Use regular local files and folders. Links and offline placeholders are unsupported.");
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

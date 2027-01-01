using PaxTrack;

// macOS path policy on an in-memory POSIX disk, so it can run anywhere.
internal static partial class LibraryTests
{
    sealed class PosixDisk : IDisk
    {
        internal readonly Dictionary<string, Node> Items = new(StringComparer.Ordinal);
        internal readonly HashSet<string> Remote = new(StringComparer.Ordinal);
        internal readonly List<string> Looked = [];
        internal PosixDisk() { foreach (string p in new[] { "/Users", "/Users/op", "/private", "/private/var", "/private/tmp", "/Volumes" }) Folder(p); Link("/tmp"); Link("/var"); }
        internal void Folder(string p) => Items[p] = new(NodeKind.Folder, false, 0x1ed, 501);
        internal void Link(string p) => Items[p] = new(NodeKind.Link, false, 0x1ed, 0);
        internal void File(string p, bool offline = false) => Items[p] = new(NodeKind.File, offline, 0x1a4, 501);
        public Node? Look(string path) { Looked.Add(path); return Items.TryGetValue(path, out var node) ? node : null; }
        public (bool, bool, string) Volume(string path) { Volumed = path; return (!Remote.Any(r => path == r || path.StartsWith(r + "/")), true, "apfs"); }
        internal string Volumed = "";
        public bool AccessList(string path) => false;
        public uint User => 501;
    }

    static void PathRules()
    {
        var disk = new PosixDisk();
        disk.File("/Users/op/Song: take 1.wav");
        disk.File("/Users/op/Cloud.wav", offline: true);
        disk.Link("/Users/op/Alias");
        disk.Folder("/Volumes/USB"); disk.File("/Volumes/USB/a.wav");
        disk.Folder("/Volumes/Share"); disk.File("/Volumes/Share/a.wav"); disk.Remote.Add("/Volumes/Share");
        disk.Items["/Users/op/pipe"] = new(NodeKind.Other, false, 0x1a4, 501);
        disk.File("/private/tmp/x.wav");
        Check(LocalFiles.LocalPath("/Users/op/Song: take 1.wav", disk) == "/Users/op/Song: take 1.wav", "a colon is an ordinary Mac file name character");
        Check(disk.Looked.SequenceEqual(["/Users", "/Users/op", "/Users/op/Song: take 1.wav"]), "ancestors first: " + string.Join(" ", disk.Looked));
        Check(LocalFiles.LocalPath("/Volumes/USB/a.wav", disk) == "/Volumes/USB/a.wav", "external disk");
        Check(LocalFiles.LocalPath("/tmp/x.wav", disk) == "/private/tmp/x.wav", "system temporary link");
        Check(LocalFiles.LocalPath("/tmpfile", disk) == "/tmpfile", "prefix is not a folder");
        Check(LocalFiles.LocalPath("/Users/op/New/Deep/set.paxtrack", disk) == "/Users/op/New/Deep/set.paxtrack" && disk.Volumed == "/Users/op", "a new file uses its closest existing folder");
        Refuse(() => LocalFiles.LocalPath("/Volumes/Share/a.wav", disk), "network volume");
        Refuse(() => LocalFiles.LocalPath("/Volumes/Share/new.wav", disk), "new file on a network volume");
        Refuse(() => LocalFiles.LocalPath("/Users/op/Cloud.wav", disk), "iCloud placeholder");
        Refuse(() => LocalFiles.LocalPath("/Users/op/Alias/a.wav", disk), "file below a link");
        Refuse(() => LocalFiles.LocalPath("/Users/op/pipe", disk), "device or pipe");
        Refuse(() => LocalFiles.LocalPath("relative.wav", disk), "relative path");
        try { LocalFiles.LocalPath(" "); throw new Exception("blank path"); } catch (ArgumentException) { checks++; }
        string real = At("real.wav");
        File.WriteAllBytes(real, [1]);
        Check(LocalFiles.LocalPath(real) == (OperatingSystem.IsMacOS() ? real.StartsWith("/private") || !real.StartsWith("/var") ? real : "/private" + real : real), "real path on this computer");
        if (OperatingSystem.IsMacOS())
        {
            File.CreateSymbolicLink(At("link.wav"), real);
            Refuse(() => LocalFiles.LocalPath(At("link.wav")), "real symbolic link");
        }
    }
}

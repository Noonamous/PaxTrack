using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;

namespace PaxTrack;

/// <summary>Imports from Mac/Native/PaxMac.c. The queue also builds for a Windows development host.</summary>
internal static unsafe partial class MacNative
{
    const string Dll = "PaxTrack.Mac";
    internal const int Abi = 1;

    [StructLayout(LayoutKind.Sequential)]
    internal struct SinkState
    {
        internal ulong Consumed, Callbacks, Underruns, Overloads;
        internal uint Queued, Flags;
    }

    internal const uint Gone = 1, Changed = 2, Layout = 4;

    [LibraryImport(Dll)] internal static partial int PaxAbi();
    [LibraryImport(Dll)] internal static partial nint PaxSinkCreate(int channels, int capacity);
    [LibraryImport(Dll)] internal static partial int PaxSinkDestroy(nint sink);
    [LibraryImport(Dll)] internal static partial void PaxSinkMute(nint sink, int muted);
    [LibraryImport(Dll)] internal static partial void PaxSinkRead(nint sink, out SinkState state);
    [LibraryImport(Dll)] internal static partial int PaxSinkWrite(nint sink, float* source, int frames);
    [LibraryImport(Dll)] internal static partial void PaxSinkDiscard(nint sink);
    [LibraryImport(Dll)] internal static partial int PaxSinkDiscarded(nint sink);
    [LibraryImport(Dll)] internal static partial nint PaxOutputAddress();
    [LibraryImport(Dll)] internal static partial nint PaxNoticeAddress();

    // macOS only. Absent from the development build.
    [LibraryImport(Dll)] internal static partial int PaxThreadEnter(double periodMs, double workMs, double limitMs);
    [LibraryImport(Dll)] internal static partial int PaxThreadLeave();
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int PaxNode(string path, out int kind, out int offline, out int mode, out uint owner, out int links);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)]
    internal static partial int PaxVolume(string path, out int traits, byte* format, int size);
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)] internal static partial int PaxAccessList(string path);
    [LibraryImport(Dll)] internal static partial uint PaxUser();
    [LibraryImport(Dll, StringMarshalling = StringMarshalling.Utf8)] internal static partial int PaxPrivateFolder(string path);

    // Load both components from the application folder only. This also maps the
    // Windows file name in the shared Stretch.cs to its macOS counterpart.
    [ModuleInitializer]
    internal static void Register() => NativeLibrary.SetDllImportResolver(typeof(MacNative).Assembly, Resolve);

    static nint Resolve(string name, Assembly assembly, DllImportSearchPath? search)
    {
        string? part = name switch { Dll => "PaxTrack.Mac", "PaxTrack.Stretch.dll" => "PaxTrack.Stretch", _ => null };
        if (part == null) return 0;
        string file = OperatingSystem.IsWindows() ? part + ".dll" : $"lib{part}.dylib";
        return NativeLibrary.Load(Path.Combine(AppContext.BaseDirectory, file));
    }
}

// Development host only. Windows rounds short waits up to 15.6 ms unless a
// process asks for 1 ms. macOS needs no equivalent and never reaches this.
internal static partial class DevelopmentHost
{
    [LibraryImport("winmm.dll")] [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static partial uint timeBeginPeriod(uint milliseconds);
    static int asked;
    internal static void PreciseWaits()
    {
        if (OperatingSystem.IsWindows() && Interlocked.Exchange(ref asked, 1) == 0) timeBeginPeriod(1);
    }
}

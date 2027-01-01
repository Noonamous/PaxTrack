using System.Runtime.InteropServices;
using System.Text;

namespace PaxTrack;

internal sealed class CoreAudioException(int status, string action) : Exception(
    $"macOS audio could not {action} ({Code(status)}). Rescan and check routing.")
{
    internal int Status => status;
    // Most CoreAudio errors are four printable characters.
    internal static string Code(int status)
    {
        Span<char> text = stackalloc char[4];
        for (int i = 0; i < 4; i++)
        {
            char c = (char)((status >> (24 - i * 8)) & 0xff);
            if (c is < ' ' or > '~') return status.ToString();
            text[i] = c;
        }
        return new string(text);
    }
}

/// <summary>What the output sink needs from the audio system. Tests supply an in-memory one.</summary>
internal interface ICoreAudio
{
    uint[] Devices();
    string Uid(uint device);
    string Name(uint device);
    bool Alive(uint device);
    bool Hidden(uint device);
    int Owner(uint device);              // Exclusive owner's process, or -1.
    double Rate(uint device);
    int[] Streams(uint device);          // Channels in each output buffer.
    bool FloatStreams(uint device);      // Every output stream mixes packed 32-bit float.
    int BufferFrames(uint device);
    int DelayFrames(uint device);        // Device, safety offset and longest stream.
    uint SpeakerMask(uint device, int channels);
    nint Attach(uint device, nint sink);
    void Detach(uint device, nint attachment);
    void Watch(uint device, nint sink, bool on);
    void Start(uint device, nint attachment);
    void Stop(uint device, nint attachment);
}

/// <summary>
/// CoreAudio hardware abstraction layer. Original declarations of a public C API.
/// Reads properties and runs one callback. It never sets a device rate, volume,
/// buffer size, default device or exclusive ownership.
/// </summary>
internal sealed unsafe partial class CoreAudio : ICoreAudio
{
    const string Hal = "/System/Library/Frameworks/CoreAudio.framework/CoreAudio";
    const string Foundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    const uint SystemObject = 1;

    [StructLayout(LayoutKind.Sequential)]
    readonly struct Address(uint selector, uint scope)
    {
        readonly uint selector = selector, scope = scope, element = 0;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct StreamFormat // AudioStreamBasicDescription
    {
        internal double Rate;
        internal uint Id, Flags, BytesPerPacket, FramesPerPacket, BytesPerFrame, Channels, Bits, Reserved;
    }

    [LibraryImport(Hal)] private static partial int AudioObjectGetPropertyDataSize(uint item, in Address address, uint qualifierSize, nint qualifier, out uint size);
    [LibraryImport(Hal)] private static partial int AudioObjectGetPropertyData(uint item, in Address address, uint qualifierSize, nint qualifier, ref uint size, void* data);
    [LibraryImport(Hal)] private static partial int AudioObjectSetPropertyData(uint item, in Address address, uint qualifierSize, nint qualifier, uint size, void* data);
    [LibraryImport(Hal)] private static partial int AudioObjectAddPropertyListener(uint item, in Address address, nint listener, nint context);
    [LibraryImport(Hal)] private static partial int AudioObjectRemovePropertyListener(uint item, in Address address, nint listener, nint context);
    [LibraryImport(Hal)] private static partial int AudioDeviceCreateIOProcID(uint device, nint callback, nint context, out nint attachment);
    [LibraryImport(Hal)] private static partial int AudioDeviceDestroyIOProcID(uint device, nint attachment);
    [LibraryImport(Hal)] private static partial int AudioDeviceStart(uint device, nint attachment);
    [LibraryImport(Hal)] private static partial int AudioDeviceStop(uint device, nint attachment);
    [LibraryImport(Foundation)] private static partial nint CFStringGetLength(nint text);
    [LibraryImport(Foundation)] private static partial byte CFStringGetCString(nint text, byte* buffer, nint size, uint encoding);
    [LibraryImport(Foundation)] private static partial void CFRelease(nint item);

    internal static uint Code(string text) =>
        (uint)text[0] << 24 | (uint)text[1] << 16 | (uint)text[2] << 8 | text[3];
    static readonly uint Global = Code("glob"), Output = Code("outp");
    static int listening;

    internal CoreAudio()
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException("CoreAudio needs macOS.");
        // Deliver this process's notices on CoreAudio's own thread instead of the
        // main run loop, so a busy window cannot delay a removal notice.
        if (Interlocked.Exchange(ref listening, 1) == 0)
        {
            nint none = 0;
            AudioObjectSetPropertyData(SystemObject, new Address(Code("rnlp"), Global), 0, 0, (uint)sizeof(nint), &none);
        }
    }

    static void Check(int status, string action)
    {
        if (status != 0) throw new CoreAudioException(status, action);
    }

    static T Get<T>(uint item, string selector, uint scope) where T : unmanaged
    {
        T value = default;
        uint size = (uint)sizeof(T);
        Check(AudioObjectGetPropertyData(item, new Address(Code(selector), scope), 0, 0, ref size, &value), $"read “{selector}”");
        if (size != sizeof(T)) throw new CoreAudioException(Bad, $"read “{selector}”");
        return value;
    }

    const int Bad = 0x2173697a; // '!siz'

    static T GetOr<T>(uint item, string selector, uint scope, T missing) where T : unmanaged
    {
        T value = default;
        uint size = (uint)sizeof(T);
        return AudioObjectGetPropertyData(item, new Address(Code(selector), scope), 0, 0, ref size, &value) == 0 && size == sizeof(T)
            ? value : missing;
    }

    static byte[] GetBytes(uint item, string selector, uint scope)
    {
        var address = new Address(Code(selector), scope);
        Check(AudioObjectGetPropertyDataSize(item, address, 0, 0, out uint size), $"read “{selector}”");
        if (size > 1 << 20) throw new CoreAudioException(Bad, $"read “{selector}”");
        var data = new byte[size];
        if (size == 0) return data;
        fixed (byte* p = data) Check(AudioObjectGetPropertyData(item, address, 0, 0, ref size, p), $"read “{selector}”");
        return data.AsSpan(0, (int)Math.Min(size, data.Length)).ToArray();
    }

    static string GetText(uint item, string selector)
    {
        nint text = Get<nint>(item, selector, Global);
        if (text == 0) return "";
        try
        {
            int room = checked((int)CFStringGetLength(text) * 4 + 1);
            var buffer = new byte[room];
            fixed (byte* p = buffer)
                return CFStringGetCString(text, p, room, 0x08000100) != 0 // UTF-8
                    ? Encoding.UTF8.GetString(buffer, 0, Array.IndexOf(buffer, (byte)0)) : "";
        }
        finally { CFRelease(text); }
    }

    public uint[] Devices() => MemoryMarshal.Cast<byte, uint>(GetBytes(SystemObject, "dev#", Global)).ToArray();
    public string Uid(uint device) => GetText(device, "uid ");
    public string Name(uint device) => GetText(device, "lnam");
    public bool Alive(uint device) => Get<uint>(device, "livn", Global) != 0;
    public bool Hidden(uint device) => GetOr(device, "hidn", Global, 0u) != 0;
    public int Owner(uint device) => GetOr(device, "oink", Global, -1);
    public double Rate(uint device) => Get<double>(device, "nsrt", Global);
    public int BufferFrames(uint device) => checked((int)Get<uint>(device, "fsiz", Global));
    public int[] Streams(uint device) => ReadBuffers(GetBytes(device, "slay", Output));

    static ReadOnlySpan<uint> StreamIds(byte[] data) => MemoryMarshal.Cast<byte, uint>(data);

    public bool FloatStreams(uint device)
    {
        var streams = StreamIds(GetBytes(device, "stm#", Output));
        foreach (uint stream in streams)
            if (!Native(Get<StreamFormat>(stream, "sfmt", Global))) return false;
        return streams.Length > 0;
    }

    // Linear PCM, float (1) and packed (8), native byte order (no 2), interleaved (no 32).
    internal static bool Native(StreamFormat format) =>
        format.Id == Code("lpcm") && (format.Flags & (1 | 2 | 8 | 32)) == (1 | 8) &&
        format.Bits == 32 && format.BytesPerFrame == format.Channels * 4;

    public int DelayFrames(uint device)
    {
        uint stream = 0;
        foreach (uint id in StreamIds(GetBytes(device, "stm#", Output)))
            stream = Math.Max(stream, GetOr(id, "ltnc", Global, 0u));
        ulong total = (ulong)GetOr(device, "ltnc", Output, 0u) + GetOr(device, "saft", Output, 0u) + stream;
        return (int)Math.Min(total, 1_000_000);
    }

    public uint SpeakerMask(uint device, int channels)
    {
        try { return ReadMask(GetBytes(device, "srnd", Output), channels); }
        catch (CoreAudioException) { return 0; }
    }

    // AudioBufferList: count, padding, then {channels, bytes, pointer} records.
    internal static int[] ReadBuffers(ReadOnlySpan<byte> data)
    {
        if (data.Length < 8) return [];
        uint count = MemoryMarshal.Read<uint>(data);
        if (count > 64 || data.Length < 8 + count * 16) throw new NotSupportedException("Unreadable output stream layout.");
        var result = new int[count];
        for (int i = 0; i < count; i++) result[i] = (int)Math.Min(1024u, MemoryMarshal.Read<uint>(data[(8 + i * 16)..]));
        return result;
    }

    // Describe speakers only when each channel has one ordinary position and they
    // are in Windows mask order. Labels 1 to 18 are the same positions as bits 0
    // to 17. Anything else is reported as unlabelled, which is what most
    // multichannel interfaces are.
    internal static uint ReadMask(ReadOnlySpan<byte> data, int channels)
    {
        if (data.Length < 12) return 0;
        uint tag = MemoryMarshal.Read<uint>(data), bitmap = MemoryMarshal.Read<uint>(data[4..]), count = MemoryMarshal.Read<uint>(data[8..]);
        uint mask = 0;
        if (tag == (101u << 16 | 2)) mask = 3; // kAudioChannelLayoutTag_Stereo
        else if (tag == 1u << 16) mask = bitmap & 0x3ffff;
        else if (tag == 0 && count == channels && data.Length >= 12 + count * 20)
        {
            uint previous = 0;
            for (int i = 0; i < count; i++)
            {
                uint label = MemoryMarshal.Read<uint>(data[(12 + i * 20)..]);
                if (label is < 1 or > 18 || label <= previous) return 0;
                mask |= 1u << (int)(previous = label) - 1;
            }
        }
        return System.Numerics.BitOperations.PopCount(mask) == channels ? mask : 0;
    }

    public nint Attach(uint device, nint sink)
    {
        Check(AudioDeviceCreateIOProcID(device, MacNative.PaxOutputAddress(), sink, out nint attachment), "open the output");
        IgnoreInputs(device, attachment);
        return attachment;
    }

    // A callback on a two-way interface also receives its inputs unless each input
    // stream is switched off for that callback. PaxTrack never listens, and this
    // keeps macOS from asking for the microphone. If it is refused, output still
    // works and the callback ignores the input pointer.
    static void IgnoreInputs(uint device, nint attachment)
    {
        var address = new Address(Code("suse"), Code("inpt"));
        if (AudioObjectGetPropertyDataSize(device, address, 0, 0, out uint size) != 0 || size is < 16 or > 4096) return;
        // AudioHardwareIOProcStreamUsage: callback, stream count, one flag each.
        var usage = new byte[size];
        MemoryMarshal.Write(usage, attachment);
        fixed (byte* p = usage)
        {
            if (AudioObjectGetPropertyData(device, address, 0, 0, ref size, p) != 0) return;
            usage.AsSpan(12).Clear();
            AudioObjectSetPropertyData(device, address, 0, 0, size, p);
        }
    }

    public void Detach(uint device, nint attachment) => AudioDeviceDestroyIOProcID(device, attachment);

    static readonly (string Selector, bool Output)[] Watched = [("livn", false), ("nsrt", false), ("slay", true), ("over", false)];

    public void Watch(uint device, nint sink, bool on)
    {
        nint listener = MacNative.PaxNoticeAddress();
        foreach (var (selector, output) in Watched)
        {
            var address = new Address(Code(selector), output ? Output : Global);
            if (!on) AudioObjectRemovePropertyListener(device, address, listener, sink);
            // The overload counter is only diagnostic. The other three are not optional.
            else if (AudioObjectAddPropertyListener(device, address, listener, sink) is int status and not 0 && selector != "over")
                throw new CoreAudioException(status, "watch the output");
        }
    }

    public void Start(uint device, nint attachment) => Check(AudioDeviceStart(device, attachment), "start the output");
    public void Stop(uint device, nint attachment) => AudioDeviceStop(device, attachment);
}

using System.Runtime.InteropServices;
using System.Text;

namespace PaxTrack;

/// <summary>Test-only encoder. Writes an isolated 500 Hz sine through AudioToolbox. No playback.</summary>
internal static unsafe partial class MacFixtures
{
    const string Toolbox = "/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox";
    const string Foundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    [LibraryImport(Toolbox)] private static partial int ExtAudioFileCreateWithURL(nint url, uint type, CoreAudio.StreamFormat* format, nint layout, uint flags, out nint file);
    [LibraryImport(Toolbox)] private static partial int ExtAudioFileSetProperty(nint file, uint property, uint size, void* data);
    [LibraryImport(Toolbox)] private static partial int ExtAudioFileWrite(nint file, uint frames, BufferList* data);
    [LibraryImport(Toolbox)] private static partial int ExtAudioFileDispose(nint file);
    [LibraryImport(Foundation)] private static partial nint CFURLCreateFromFileSystemRepresentation(nint allocator, byte* path, nint length, byte folder);
    [LibraryImport(Foundation)] private static partial void CFRelease(nint item);

    [StructLayout(LayoutKind.Sequential)]
    struct BufferList { internal uint Count, Padding, Channels, Bytes; internal void* Data; }

    /// <summary>container: m4af, adts or flac. codec: "aac ", "alac" or "flac".</summary>
    internal static void Encode(string path, string container, string codec, int frames = 96_000, int rate = 48_000)
    {
        byte[] name = Encoding.UTF8.GetBytes(path);
        nint url, file;
        fixed (byte* p = name) url = CFURLCreateFromFileSystemRepresentation(0, p, name.Length, 0);
        var target = new CoreAudio.StreamFormat { Rate = rate, Id = CoreAudio.Code(codec), Channels = 2, Flags = codec == "aac " ? 0u : 1u };
        Check(ExtAudioFileCreateWithURL(url, CoreAudio.Code(container), &target, 0, 1, out file));
        CFRelease(url);
        try
        {
            var client = new CoreAudio.StreamFormat
            {
                Rate = rate, Id = CoreAudio.Code("lpcm"), Flags = 9, Channels = 2, Bits = 32,
                FramesPerPacket = 1, BytesPerFrame = 8, BytesPerPacket = 8
            };
            Check(ExtAudioFileSetProperty(file, CoreAudio.Code("cfmt"), (uint)sizeof(CoreAudio.StreamFormat), &client));
            var samples = new float[frames * 2];
            for (int i = 0; i < frames; i++) samples[i * 2] = samples[i * 2 + 1] = (float)(.2 * Math.Sin(Math.Tau * 500 * i / rate));
            fixed (float* data = samples)
                for (int at = 0; at < frames; at += 4096)
                {
                    int count = Math.Min(4096, frames - at);
                    var list = new BufferList { Count = 1, Channels = 2, Bytes = (uint)count * 8, Data = data + at * 2 };
                    Check(ExtAudioFileWrite(file, (uint)count, &list));
                }
        }
        finally { Check(ExtAudioFileDispose(file)); }
    }

    static void Check(int status)
    {
        if (status != 0) throw new InvalidOperationException("Test encoder failed: " + CoreAudioException.Code(status));
    }
}

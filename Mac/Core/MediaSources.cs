using System.Runtime.InteropServices;
using System.Text;

namespace PaxTrack;

/// <summary>A forward-only decoder that delivers interleaved float at the file's own rate.</summary>
internal interface IMediaReader : IDisposable
{
    int Rate { get; }
    int Channels { get; }
    /// <summary>Whole frames written to the buffer. Zero is the end of the audio.</summary>
    int Read(float[] samples, int frames);
}

// FLAC, MP3, M4A and AAC through the decoders in AudioToolbox. Same header
// checks, limits and rate conversion as the Windows Media Foundation adapter.
// It reads one local file. There is no player, network source or audio device.
internal static class MediaSources
{
    internal static Func<string, IMediaReader> Open = static path => new ExtendedAudioFile(path);

    public static Pcm Read(string local, Stream file)
    {
        string kind = Path.GetExtension(local).ToLowerInvariant();
        if (kind == ".wma")
            throw new InvalidDataException("macOS cannot decode WMA. Export a WAV or FLAC file and import that.");
        Span<byte> signature = stackalloc byte[8];
        file.ReadExactly(signature);
        bool id3 = signature[..3].SequenceEqual("ID3"u8);
        bool sync = signature[0] == 0xff && (signature[1] & 0xE0) == 0xE0;
        bool valid = kind switch
        {
            ".mp3" or ".aac" => id3 || sync || signature[..4].SequenceEqual("ADIF"u8),
            ".flac" => id3 || signature[..4].SequenceEqual("fLaC"u8),
            ".m4a" => signature[4..].SequenceEqual("ftyp"u8),
            _ => false
        };
        if (!valid) throw new InvalidDataException("The file header does not match the selected audio format.");
        try
        {
            using var reader = Open(local);
            return Decode(reader);
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or PlatformNotSupportedException)
        {
            throw new InvalidDataException("The macOS audio decoders are unavailable. Use a standard WAV file.", e);
        }
    }

    static Pcm Decode(IMediaReader reader)
    {
        if (reader.Channels is not (1 or 2) || reader.Rate is < 8000 or > 192000)
            throw new InvalidDataException("Export a mono or stereo WAV with a sample rate between 8 and 192 kHz.");
        const int block = 8192;
        var result = new RateConverter(reader.Rate, reader.Channels);
        var samples = new float[block * reader.Channels];
        while (true)
        {
            int frames = reader.Read(samples, block);
            if (frames is < 0 or > block) throw new InvalidDataException("macOS returned a partial audio frame.");
            if (frames == 0) return result.Finish();
            result.Add(samples.AsSpan(0, frames * reader.Channels));
        }
    }
}

/// <summary>ExtAudioFile from AudioToolbox. Original declarations of a public C API.</summary>
internal sealed unsafe partial class ExtendedAudioFile : IMediaReader
{
    const string Toolbox = "/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox";
    const string Foundation = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    [LibraryImport(Toolbox)] private static partial int ExtAudioFileOpenURL(nint url, out nint file);
    [LibraryImport(Toolbox)] private static partial int ExtAudioFileGetProperty(nint file, uint property, ref uint size, void* data);
    [LibraryImport(Toolbox)] private static partial int ExtAudioFileSetProperty(nint file, uint property, uint size, void* data);
    [LibraryImport(Toolbox)] private static partial int ExtAudioFileRead(nint file, ref uint frames, BufferList* data);
    [LibraryImport(Toolbox)] private static partial int ExtAudioFileDispose(nint file);
    [LibraryImport(Foundation)] private static partial nint CFURLCreateFromFileSystemRepresentation(nint allocator, byte* path, nint length, byte folder);
    [LibraryImport(Foundation)] private static partial void CFRelease(nint item);

    [StructLayout(LayoutKind.Sequential)]
    struct BufferList // AudioBufferList with one buffer. The record is pointer-aligned.
    {
        internal uint Count, Padding, Channels, Bytes;
        internal void* Data;
    }

    nint file;
    public int Rate { get; }
    public int Channels { get; }

    internal ExtendedAudioFile(string path)
    {
        if (!OperatingSystem.IsMacOS()) throw new PlatformNotSupportedException();
        byte[] name = Encoding.UTF8.GetBytes(path);
        nint url;
        fixed (byte* p = name) url = CFURLCreateFromFileSystemRepresentation(0, p, name.Length, 0);
        if (url == 0) throw new InvalidDataException("Choose a local recording with a readable name.");
        try { Check(ExtAudioFileOpenURL(url, out file)); }
        finally { CFRelease(url); }
        try
        {
            CoreAudio.StreamFormat format = default;
            uint size = (uint)sizeof(CoreAudio.StreamFormat);
            Check(ExtAudioFileGetProperty(file, CoreAudio.Code("ffmt"), ref size, &format));
            if (!double.IsInteger(format.Rate) || format.Rate is < 8000 or > 192000 || format.Channels is not (1 or 2))
                throw new InvalidDataException("Export a mono or stereo WAV with a sample rate between 8 and 192 kHz.");
            Rate = (int)format.Rate;
            Channels = (int)format.Channels;
            // Decode only. The shared RateConverter does any resampling, so every
            // format gets the same filter that a WAV file does.
            var client = new CoreAudio.StreamFormat
            {
                Rate = Rate, Id = CoreAudio.Code("lpcm"), Flags = 1 | 8, Channels = (uint)Channels, Bits = 32,
                FramesPerPacket = 1, BytesPerFrame = (uint)Channels * 4, BytesPerPacket = (uint)Channels * 4
            };
            Check(ExtAudioFileSetProperty(file, CoreAudio.Code("cfmt"), size, &client));
        }
        catch { Dispose(); throw; }
    }

    public int Read(float[] samples, int frames)
    {
        fixed (float* data = samples)
        {
            var list = new BufferList { Count = 1, Channels = (uint)Channels, Bytes = (uint)(frames * Channels * 4), Data = data };
            uint count = (uint)frames;
            Check(ExtAudioFileRead(file, ref count, &list));
            return (int)count;
        }
    }

    static void Check(int status)
    {
        if (status != 0)
            throw new InvalidDataException($"macOS could not decode this stem ({CoreAudioException.Code(status)}). Export a standard WAV and retry.");
    }

    public void Dispose()
    {
        if (file != 0) ExtAudioFileDispose(file);
        file = 0;
    }
}

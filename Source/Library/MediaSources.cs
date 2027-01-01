using System;
using System.IO;
using System.Runtime.InteropServices;

namespace PaxTrack;

// Original, minimal Windows Media Foundation ABI adapter. A file byte stream
// and a synchronous source reader are the only source objects. There is no
// playback topology, network URL resolver, capture device or audio endpoint.
internal static class MediaSources
{
    const uint FirstAudio = 0xfffffffd;
    const uint AllStreams = 0xfffffffe;
    const uint Error = 1, End = 2, FormatChanged = 0x30, StreamTick = 0x100;
    static readonly Guid Major = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    static readonly Guid Subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    static readonly Guid Audio = new("73647561-0000-0010-8000-00aa00389b71");
    static readonly Guid PcmType = new("00000001-0000-0010-8000-00aa00389b71");
    static readonly Guid FloatType = new("00000003-0000-0010-8000-00aa00389b71");
    static readonly Guid Rate = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
    static readonly Guid Channels = new("37e48bf5-645e-4c5b-89de-ada9e29b696a");
    static readonly Guid Bits = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");
    static readonly Guid Align = new("322de230-9eeb-43bd-ab7a-ff412251541d");

    [DllImport("ole32.dll")] static extern int CoInitializeEx(nint reserved, uint flags);
    [DllImport("ole32.dll")] static extern void CoUninitialize();
    [DllImport("mfplat.dll")] static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll")] static extern int MFShutdown();
    [DllImport("mfplat.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    static extern int MFCreateFile(int access, int mode, int flags, string path, out nint stream);
    [DllImport("mfplat.dll")] static extern int MFCreateMediaType(out nint type);
    [DllImport("mfreadwrite.dll")] static extern int MFCreateSourceReaderFromByteStream(nint stream, nint settings, out nint reader);

    delegate int Select(nint reader, uint stream, int enabled);
    delegate int SetType(nint reader, uint stream, nint reserved, nint type);
    delegate int GetTypeAt(nint reader, uint stream, out nint type);
    delegate int SetGuid(nint type, in Guid key, in Guid value);
    delegate int GetGuid(nint type, in Guid key, out Guid value);
    delegate int GetInt(nint type, in Guid key, out int value);
    delegate int ReadSample(nint reader, uint stream, uint control, out uint index, out uint flags, out long time, out nint sample);
    delegate int Contiguous(nint sample, out nint buffer);
    delegate int LockBuffer(nint buffer, out nint data, out int capacity, out int length);
    delegate int UnlockBuffer(nint buffer);

    static T Slot<T>(nint instance, int index) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(instance), index * IntPtr.Size));

    static void Check(int result)
    {
        if (result < 0)
            throw new InvalidDataException($"Windows could not decode this stem (0x{result:X8}). Export a standard WAV and retry.");
    }

    public static Pcm Read(string local, Stream file)
    {
        Span<byte> signature = stackalloc byte[8];
        file.ReadExactly(signature);
        bool id3 = signature[..3].SequenceEqual("ID3"u8);
        bool sync = signature[0] == 0xff && (signature[1] & 0xE0) == 0xE0;
        bool valid = Path.GetExtension(local).ToLowerInvariant() switch
        {
            ".mp3" or ".aac" => id3 || sync || signature[..4].SequenceEqual("ADIF"u8),
            ".flac" => id3 || signature[..4].SequenceEqual("fLaC"u8),
            ".m4a" => signature[4..].SequenceEqual("ftyp"u8),
            ".wma" => signature.SequenceEqual(new byte[] { 0x30, 0x26, 0xb2, 0x75, 0x8e, 0x66, 0xcf, 0x11 }),
            _ => false
        };
        if (!valid) throw new InvalidDataException("The file header does not match the selected audio format.");
        try
        {
            int apartment = CoInitializeEx(0, 0);
            // An existing STA is already initialized. Only release our own count.
            if (apartment != unchecked((int)0x80010106)) Check(apartment);
            try
            {
                Check(MFStartup(0x00020070, 1)); // MFSTARTUP_NOSOCKET
                nint stream = 0, reader = 0;
                try
                {
                    Check(MFCreateFile(1, 0, 0, local, out stream));
                    Check(MFCreateSourceReaderFromByteStream(stream, 0, out reader));
                    Check(Slot<Select>(reader, 4)(reader, AllStreams, 0));
                    Check(Slot<Select>(reader, 4)(reader, FirstAudio, 1));
                    if (RequestFormat(reader, FloatType) < 0) Check(RequestFormat(reader, PcmType));
                    return Decode(reader, FormatOf(reader));
                }
                finally
                {
                    if (reader != 0) Marshal.Release(reader);
                    if (stream != 0) Marshal.Release(stream);
                    MFShutdown();
                }
            }
            finally { if (apartment >= 0) CoUninitialize(); }
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException)
        {
            throw new InvalidDataException("Windows Media Foundation is unavailable. Use a standard WAV file.", e);
        }
    }

    static int RequestFormat(nint reader, Guid subtype)
    {
        Check(MFCreateMediaType(out var type));
        try
        {
            var put = Slot<SetGuid>(type, 24); // IMFAttributes.SetGUID
            Check(put(type, Major, Audio));
            Check(put(type, Subtype, subtype));
            return Slot<SetType>(reader, 7)(reader, FirstAudio, 0, type);
        }
        finally { Marshal.Release(type); }
    }

    readonly record struct Format(int Rate, int Channels, int Bits, bool Float)
    {
        public int Stride => Channels * Bits / 8;
    }

    static Format FormatOf(nint reader)
    {
        Check(Slot<GetTypeAt>(reader, 6)(reader, FirstAudio, out var type));
        try
        {
            var get = Slot<GetInt>(type, 7); // IMFAttributes.GetUINT32
            Check(get(type, Rate, out var rate));
            Check(get(type, Channels, out var channels));
            Check(get(type, Bits, out var bits));
            Check(get(type, Align, out var align));
            Check(Slot<GetGuid>(type, 10)(type, Subtype, out var subtype));
            if (channels is not (1 or 2) || rate is < 8000 or > 192000 ||
                !(subtype == PcmType && bits is 8 or 16 or 24 or 32 || subtype == FloatType && bits == 32) ||
                align != channels * bits / 8)
                throw new InvalidDataException("Export a mono or stereo WAV with a sample rate between 8 and 192 kHz.");
            return new Format(rate, channels, bits, subtype == FloatType);
        }
        finally { Marshal.Release(type); }
    }

    static Pcm Decode(nint reader, Format format)
    {
        var result = new RateConverter(format.Rate, format.Channels);
        var read = Slot<ReadSample>(reader, 9);
        var bytes = new byte[8192 * format.Stride];
        var samples = new float[8192 * format.Channels];
        int empty = 0;
        while (true)
        {
            int hr = read(reader, FirstAudio, 0, out _, out var flags, out _, out var sample);
            try
            {
                Check(hr);
                if ((flags & (Error | StreamTick)) != 0 || ((flags & FormatChanged) != 0 && FormatOf(reader) != format))
                    throw new InvalidDataException("A discontinuity or format change was detected. Export a continuous WAV.");
                if (sample != 0 && Append(sample, format, bytes, samples, result))
                    empty = 0;
                else if (++empty > 64)
                    throw new InvalidDataException("The audio decoder stopped returning frames.");
                if ((flags & End) != 0) break;
            }
            finally { if (sample != 0) Marshal.Release(sample); }
        }
        return result.Finish();
    }

    static bool Append(nint sample, Format format, byte[] bytes, float[] samples, RateConverter sink)
    {
        Check(Slot<Contiguous>(sample, 41)(sample, out var buffer));
        try
        {
            Check(Slot<LockBuffer>(buffer, 3)(buffer, out var data, out int capacity, out int length));
            try
            {
                if (length < 0 || length > capacity || length % format.Stride != 0 || (length != 0 && data == 0))
                    throw new InvalidDataException("Windows returned a partial audio frame.");
                for (int i = 0; i < length;)
                {
                    int block = Math.Min(length - i, bytes.Length);
                    int n = block / format.Stride * format.Channels;
                    if (format.Float) Marshal.Copy(data + i, samples, 0, n);
                    else
                    {
                        Marshal.Copy(data + i, bytes, 0, block);
                        WaveDecoder.DecodeSamples(bytes.AsSpan(0, block), samples.AsSpan(0, n), false, format.Bits);
                    }
                    sink.Add(samples.AsSpan(0, n));
                    i += block;
                }
                return length > 0;
            }
            finally { Check(Slot<UnlockBuffer>(buffer, 4)(buffer)); }
        }
        finally { Marshal.Release(buffer); }
    }
}

using System.Buffers.Binary;
using System.Runtime.InteropServices;

// Test-only software encoder. Feeds an isolated sine to a local Media Foundation
// file writer. Does not create a playback session or use an audio endpoint.
internal static class CodecFixtures
{
    static readonly Guid Major = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    static readonly Guid Subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    static readonly Guid Audio = new("73647561-0000-0010-8000-00aa00389b71");
    static readonly Guid Rate = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
    static readonly Guid Channels = new("37e48bf5-645e-4c5b-89de-ada9e29b696a");
    static readonly Guid Bits = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");
    static readonly Guid Align = new("322de230-9eeb-43bd-ab7a-ff412251541d");
    static readonly Guid Average = new("1aab75c8-cfef-451c-ab95-ac034b8e1731");
    static Guid Codec(int code) => new(code, 0, 0x10, 0x80, 0, 0, 0xaa, 0, 0x38, 0x9b, 0x71);

    [DllImport("ole32.dll")] static extern int CoInitializeEx(nint reserved, uint flags);
    [DllImport("ole32.dll")] static extern void CoUninitialize();
    [DllImport("mfplat.dll")] static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll")] static extern int MFShutdown();
    [DllImport("mfplat.dll")] static extern int MFCreateMediaType(out nint type);
    [DllImport("mfplat.dll")] static extern int MFCreateSample(out nint sample);
    [DllImport("mfplat.dll")] static extern int MFCreateMemoryBuffer(int length, out nint buffer);
    [DllImport("mf.dll")] static extern int MFTranscodeGetAudioOutputAvailableTypes(in Guid codec, int flags, nint settings, out nint list);
    [DllImport("mfreadwrite.dll", ExactSpelling = true, CharSet = CharSet.Unicode)]
    static extern int MFCreateSinkWriterFromURL(string path, nint stream, nint settings, out nint writer);

    delegate int GetCount(nint list, out int count);
    delegate int GetAt(nint list, int index, out nint item);
    delegate int SetGuid(nint type, in Guid key, in Guid value);
    delegate int SetInt(nint type, in Guid key, int value);
    delegate int GetInt(nint type, in Guid key, out int value);
    delegate int AddStream(nint writer, nint type, out int index);
    delegate int SetType(nint writer, int index, nint type, nint parameters);
    delegate int Simple(nint p);
    delegate int Write(nint writer, int index, nint sample);
    delegate int LockBuffer(nint buffer, out nint data, out int capacity, out int length);
    delegate int SetLength(nint buffer, int length);
    delegate int Time(nint sample, long value);
    delegate int PutBuffer(nint sample, nint buffer);
    static T Slot<T>(nint p, int n) where T : Delegate =>
        Marshal.GetDelegateForFunctionPointer<T>(Marshal.ReadIntPtr(Marshal.ReadIntPtr(p), n * IntPtr.Size));
    static void Ok(int hr, [System.Runtime.CompilerServices.CallerLineNumber] int line = 0)
    {
        if (hr < 0) throw new InvalidOperationException($"Synthetic file encoder unavailable at {line} (0x{hr:X8}).");
    }

    static nint GetEncoder(int tag)
    {
        Ok(MFTranscodeGetAudioOutputAvailableTypes(Codec(tag), 0x51, 0, out var list));
        nint selected = 0;
        try
        {
            Ok(Slot<GetCount>(list, 3)(list, out int count));
            Guid mediaId = new("44ae0fa8-ea31-4109-8d2e-4cae4997c555");
            int best = int.MaxValue;
            for (int i = 0; i < count; i++)
            {
                Ok(Slot<GetAt>(list, 4)(list, i, out nint item));
                nint type = 0;
                try
                {
                    Ok(Marshal.QueryInterface(item, in mediaId, out type));
                    var read = Slot<GetInt>(type, 7);
                    if (read(type, Rate, out var rate) < 0 || rate != 48000 ||
                        read(type, Channels, out var channels) < 0 || channels != 2 ||
                        read(type, Average, out var bytes) < 0) continue;
                    int delta = Math.Abs(bytes - 16000);
                    if (delta < best)
                    {
                        if (selected != 0) Marshal.Release(selected);
                        selected = type;
                        type = 0;
                        best = delta;
                    }
                }
                finally
                {
                    if (type != 0) Marshal.Release(type);
                    Marshal.Release(item);
                }
            }
            if (selected == 0) throw new InvalidOperationException("No software encoder for this test.");
            return selected;
        }
        finally { Marshal.Release(list); }
    }

    public static void Encode(string path, int tag)
    {
        Ok(CoInitializeEx(0, 0));
        try
        {
            Ok(MFStartup(0x20070, 1));
            nint writer = 0, input = 0, output = 0;
            try
            {
                output = GetEncoder(tag);
                Ok(MFCreateSinkWriterFromURL(path, 0, 0, out writer));
                Ok(Slot<AddStream>(writer, 3)(writer, output, out int index));
                Ok(MFCreateMediaType(out input));
                var guid = Slot<SetGuid>(input, 24);
                var put = Slot<SetInt>(input, 21);
                Ok(guid(input, Major, Audio));
                Ok(guid(input, Subtype, Codec(1)));
                Ok(put(input, Rate, 48000));
                Ok(put(input, Channels, 2));
                Ok(put(input, Bits, 16));
                Ok(put(input, Align, 4));
                Ok(put(input, Average, 192000));
                Ok(Slot<SetType>(writer, 4)(writer, index, input, 0));
                Ok(Slot<Simple>(writer, 5)(writer));
                var tone = new short[9600];
                for (int i = 0; i < 4800; i++)
                    tone[2 * i] = tone[2 * i + 1] = (short)Math.Round(4096 * Math.Sin(2 * Math.PI * i / 48));
                for (int i = 0; i < 10; i++) WriteBlock(writer, index, tone, i * 1_000_000L);
                Ok(Slot<Simple>(writer, 11)(writer));
            }
            finally
            {
                if (writer != 0) Marshal.Release(writer);
                if (input != 0) Marshal.Release(input);
                if (output != 0) Marshal.Release(output);
                MFShutdown();
            }
        }
        finally { CoUninitialize(); }
    }

    static void WriteBlock(nint writer, int index, short[] pcm, long timestamp)
    {
        nint sample = 0, buffer = 0;
        try
        {
            Ok(MFCreateSample(out sample));
            Ok(MFCreateMemoryBuffer(pcm.Length * 2, out buffer));
            Ok(Slot<LockBuffer>(buffer, 3)(buffer, out nint pointer, out _, out _));
            try { Marshal.Copy(pcm, 0, pointer, pcm.Length); }
            finally { Ok(Slot<Simple>(buffer, 4)(buffer)); }
            Ok(Slot<SetLength>(buffer, 6)(buffer, pcm.Length * 2));
            Ok(Slot<PutBuffer>(sample, 42)(sample, buffer));
            Ok(Slot<Time>(sample, 36)(sample, timestamp));
            Ok(Slot<Time>(sample, 38)(sample, 1_000_000));
            Ok(Slot<Write>(writer, 6)(writer, index, sample));
        }
        finally
        {
            if (buffer != 0) Marshal.Release(buffer);
            if (sample != 0) Marshal.Release(sample);
        }
    }

    public static void MakeAdts(string generatedM4a, string path)
    {
        // These fixtures contain exactly one stereo AAC-LC track. Reframe its
        // 48 kHz access units with a seven-byte ADTS header for the raw AAC test.
        ReadOnlySpan<byte> data = File.ReadAllBytes(generatedM4a);
        int table = data.IndexOf("stsz"u8);
        int offset = data.IndexOf("mdat"u8) + 4;
        if (table < 0 || offset < 4 || BinaryPrimitives.ReadInt32BigEndian(data[(table + 8)..]) != 0)
            throw new InvalidDataException("Unexpected synthetic M4A layout.");
        int count = BinaryPrimitives.ReadInt32BigEndian(data[(table + 12)..]);
        int co = data.IndexOf("stco"u8);
        if (co < 0 || BinaryPrimitives.ReadInt32BigEndian(data[(co + 8)..]) != 1)
            throw new InvalidDataException("Expected one audio chunk in the synthetic fixture.");
        offset = BinaryPrimitives.ReadInt32BigEndian(data[(co + 12)..]);
        using var output = File.Create(path);
        for (int i = 0; i < count; i++)
        {
            int size = BinaryPrimitives.ReadInt32BigEndian(data[(table + 16 + i * 4)..]);
            int length = size + 7;
            output.Write(new byte[] { 0xff, 0xf1, 0x4c, (byte)(0x80 | (length >> 11)), (byte)(length >> 3),
                                      (byte)((length << 5) | 0x1f), 0xfc });
            output.Write(data.Slice(offset, size));
            offset += size;
        }
    }
}

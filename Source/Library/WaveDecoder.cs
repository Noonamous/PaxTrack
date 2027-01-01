using System;
using System.Buffers.Binary;
using System.IO;
using System.Runtime.InteropServices;

namespace PaxTrack;

/// <summary>Converts a local stem to floating-point interleaved 48 kHz audio without playing it.</summary>
public static class WaveDecoder
{
    static readonly Guid PcmType = new("00000001-0000-0010-8000-00aa00389b71");
    static readonly Guid FloatType = new("00000003-0000-0010-8000-00aa00389b71");

    public static Pcm Read(string path)
    {
        string local = LocalFiles.LocalPath(path);
        using var file = new FileStream(local, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan);
        if (file.Length is < 8 or > uint.MaxValue)
            throw new InvalidDataException("Choose a local recording smaller than 4 GiB.");
        return Path.GetExtension(local).ToLowerInvariant() switch
        {
            ".wav" or ".wave" => ReadWave(file),
            ".flac" or ".mp3" or ".m4a" or ".aac" or ".wma" => MediaSources.Read(local, file),
            _ => throw new InvalidDataException("Choose a WAV, FLAC, MP3, M4A, AAC or WMA file.")
        };
    }

    static Pcm ReadWave(Stream file)
    {
        using var input = new BinaryReader(file, System.Text.Encoding.UTF8, leaveOpen: true);
        if (file.Length < 12 || input.ReadUInt32() != 0x46464952)
            throw new InvalidDataException("Expected a RIFF WAV file. Export a standard mono or stereo WAV.");
        long limit = input.ReadUInt32() + 8L;
        if (limit > file.Length || limit < 36 || input.ReadUInt32() != 0x45564157)
            throw new InvalidDataException("Invalid or truncated WAVE container.");
        long start = -1, length = 0;
        int encoding = 0, channels = 0, rate = 0, bits = 0, align = 0, chunks = 0;
        while (file.Position < limit)
        {
            if (file.Position + 8 > limit || ++chunks > 65536)
                throw new InvalidDataException("The WAV chunk layout is invalid.");
            uint kind = input.ReadUInt32();
            long size = input.ReadUInt32();
            long end = file.Position + size;
            if (end > limit) throw new InvalidDataException("A WAV chunk is truncated.");
            switch (kind)
            {
                case 0x20746D66: // fmt
                    if (encoding != 0 || size < 16) throw new InvalidDataException("Invalid or duplicate WAV format.");
                    encoding = input.ReadUInt16();
                    channels = input.ReadUInt16();
                    rate = input.ReadInt32();
                    int average = input.ReadInt32();
                    align = input.ReadUInt16();
                    bits = input.ReadUInt16();
                    if (encoding == 0xFFFE)
                    {
                        if (size < 40) throw new InvalidDataException("Incomplete extensible WAV format.");
                        int extension = input.ReadUInt16();
                        int valid = input.ReadUInt16();
                        input.ReadUInt32(); // Channel mask. Mono and stereo preserve input order.
                        var type = new Guid(input.ReadBytes(16));
                        if (extension < 22 || extension > size - 18 || valid > bits)
                            throw new InvalidDataException("Invalid extensible WAV format.");
                        encoding = type == PcmType ? 1 : type == FloatType ? 3 : -1;
                    }
                    if (!(encoding == 1 && bits is 8 or 16 or 24 or 32 ||
                          encoding == 3 && bits is 32 or 64))
                        throw new InvalidDataException("Use 8/16/24/32-bit integer or 32/64-bit floating-point WAV.");
                    if (channels is not (1 or 2) || rate is < 8000 or > 192000 ||
                        align != channels * (bits / 8) || average != rate * align)
                        throw new InvalidDataException("Check the WAV header. Use mono or stereo and 8 to 192 kHz.");
                    break;
                case 0x61746164: // data
                    if (start >= 0) throw new InvalidDataException("Export a single continuous WAV data region.");
                    start = file.Position;
                    length = size;
                    break;
            }
            // Some recorders omit only the final odd-byte padding.
            file.Position = end == limit ? end : end + (size & 1);
        }

        if (start < 0 || length == 0 || align == 0 || length % align != 0)
            throw new InvalidDataException("Missing or incomplete WAV samples.");
        var output = new RateConverter(rate, channels, length / align);
        file.Position = start;
        var bytes = new byte[8192 * align];
        var samples = new float[8192 * channels];
        while (length > 0)
        {
            int count = (int)Math.Min(length, bytes.Length);
            Span<byte> block = bytes.AsSpan(0, count);
            file.ReadExactly(block);
            if (encoding == 3 && bits == 32 && BitConverter.IsLittleEndian)
                output.Add(MemoryMarshal.Cast<byte, float>(block));
            else
            {
                int n = count * 8 / bits;
                DecodeSamples(block, samples.AsSpan(0, n), encoding == 3, bits);
                output.Add(samples.AsSpan(0, n));
            }
            length -= count;
        }
        return output.Finish();
    }

    internal static void DecodeSamples(ReadOnlySpan<byte> bytes, Span<float> samples, bool floating, int bits)
    {
        int stride = bits / 8;
        for (int i = 0; i < samples.Length; i++)
        {
            var block = bytes[(i * stride)..];
            samples[i] = bits switch
            {
                8 => (block[0] - 128) / 128f,
                16 => BinaryPrimitives.ReadInt16LittleEndian(block) / 32768f,
                24 => (block[0] | block[1] << 8 | (sbyte)block[2] << 16) / 8388608f,
                32 when floating => BinaryPrimitives.ReadSingleLittleEndian(block),
                32 => BinaryPrimitives.ReadInt32LittleEndian(block) / 2147483648f,
                64 when floating => (float)BinaryPrimitives.ReadDoubleLittleEndian(block),
                _ => throw new InvalidDataException("Unsupported decoded sample format.")
            };
        }
    }
}

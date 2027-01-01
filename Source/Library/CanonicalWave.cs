using System;
using System.Buffers;
using System.IO;
using System.Threading;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace PaxTrack;

// Every set asset is a self-contained float WAV with the same 58-byte header.
// Its file name is the digest of the full WAV, including channel count and duration.
internal static class CanonicalWave
{
    public const int HeaderSize = 58;
    public static long Size(Stem stem) => HeaderSize + checked(stem.Frames * stem.Channels * 4L);

    static byte[] Header(long frames, int channels)
    {
        int length = checked((int)(frames * channels * 4));
        using var buffer = new MemoryStream(HeaderSize);
        using var wave = new BinaryWriter(buffer, Encoding.ASCII, leaveOpen: true);
        wave.Write("RIFF"u8);
        wave.Write(length + HeaderSize - 8);
        wave.Write("WAVEfmt "u8);
        wave.Write(18);
        wave.Write((ushort)3);
        wave.Write((ushort)channels);
        wave.Write(Clock.Rate);
        wave.Write(Clock.Rate * channels * 4);
        wave.Write((ushort)(channels * 4));
        wave.Write((ushort)32);
        wave.Write((ushort)0);
        wave.Write("fact"u8);
        wave.Write(4);
        wave.Write(checked((int)frames));
        wave.Write("data"u8);
        wave.Write(length);
        return buffer.ToArray();
    }

    public static void CheckSamples(ReadOnlySpan<float> data)
    {
        // Leave headroom for floating-point recordings without accepting NaN,
        // infinities or severely corrupt values that could overload a mixer.
        foreach (float sample in data)
            if (!float.IsFinite(sample) || MathF.Abs(sample) > 16f)
                throw new InvalidDataException("Invalid or excessively hot audio. Check the stem and export it again.");
    }

    public static string Write(Stream output, Pcm audio)
    {
        if (audio.Channels is not (1 or 2) || audio.Data.Length % audio.Channels != 0 ||
            audio.Frames is <= 0 or > SetRules.MaxFrames)
            throw new InvalidDataException("Expected 1 to 2 channels and no more than 30 minutes of audio.");
        if (!BitConverter.IsLittleEndian) throw new PlatformNotSupportedException("A little-endian host is required.");
        byte[] header = Header(audio.Frames, audio.Channels);
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(header);
        output.Write(header);
        ReadOnlySpan<float> remaining = audio.Data;
        while (!remaining.IsEmpty)
        {
            var samples = remaining[..Math.Min(remaining.Length, 65536)];
            CheckSamples(samples);
            var block = MemoryMarshal.AsBytes(samples);
            hash.AppendData(block);
            output.Write(block);
            remaining = remaining[samples.Length..];
        }
        return "Audio/" + Convert.ToHexStringLower(hash.GetHashAndReset()) + ".wav";
    }

    public static Pcm Decode(Stream input, Stem stem)
    {
        SetRules.Asset(stem);
        if (input.Length != Size(stem)) throw new InvalidDataException("The saved WAV size has changed.");
        var data = new float[checked((int)(stem.Frames * stem.Channels))];
        Transfer(input, stem, null, data);
        return new Pcm(data, stem.Channels);
    }

    // Import and export validate the exact same bytes as playback. Never trust
    // an archive entry's declared size, and never allocate a whole song on import.
    public static void Transfer(Stream input, Stem stem, Stream? destination, float[]? data = null,
                                CancellationToken cancellation = default, Action<int>? moved = null)
    {
        cancellation.ThrowIfCancellationRequested();
        SetRules.Asset(stem);
        byte[] header = new byte[HeaderSize];
        input.ReadExactly(header);
        if (!header.AsSpan().SequenceEqual(Header(stem.Frames, stem.Channels)))
            throw new InvalidDataException("The asset header does not match the saved stem.");
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        hash.AppendData(header);
        destination?.Write(header);
        float[] storage = data ?? ArrayPool<float>.Shared.Rent(65536);
        try
        {
            int count = checked((int)(stem.Frames * stem.Channels));
            for (int index = 0; index < count;)
            {
                cancellation.ThrowIfCancellationRequested();
                Span<float> samples = storage.AsSpan(data == null ? 0 : index, Math.Min(65536, count - index));
                Span<byte> bytes = MemoryMarshal.AsBytes(samples);
                input.ReadExactly(bytes);
                CheckSamples(samples);
                hash.AppendData(bytes);
                destination?.Write(bytes);
                moved?.Invoke(bytes.Length + (index == 0 ? HeaderSize : 0));
                index += samples.Length;
            }
        }
        finally
        {
            if (data == null) ArrayPool<float>.Shared.Return(storage, clearArray: true);
        }
        cancellation.ThrowIfCancellationRequested();
        if (input.ReadByte() != -1 || "Audio/" + Convert.ToHexStringLower(hash.GetHashAndReset()) + ".wav" != stem.File)
            throw new InvalidDataException("Audio does not match its saved fingerprint. Recover the set from a good archive.");
    }
}

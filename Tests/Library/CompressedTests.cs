using PaxTrack;
using System.Buffers.Binary;

internal static partial class LibraryTests
{
    static void Compressed()
    {
        string flac = At("Generated pulses.flac");
        File.WriteAllBytes(flac, FlacPulses());
        var decoded = WaveDecoder.Read(flac);
        Console.WriteLine($"      FLAC {decoded.Channels} ch, {decoded.Frames} frames, pulse peak {decoded.Data.Max():F5}");
        Check(decoded.Channels == 1 && decoded.Frames == 49152 && decoded.Data[100] == .125f, "FLAC sample accuracy");
        string mp3 = At("Generated silence.mp3");
        byte[] silence = new byte[384 * 48];
        for (int i = 0; i < 48; i++)
        {
            // Constant-rate MPEG-1 Layer III stereo header at 48 kHz and 128 kbit/s.
            // Empty side information means all-zero spectral data.
            BinaryPrimitives.WriteUInt32BigEndian(silence.AsSpan(384 * i), 0xfffb9400);
        }
        File.WriteAllBytes(mp3, silence);
        var muted = WaveDecoder.Read(mp3);
        Console.WriteLine($"      MP3 {muted.Channels} ch, {muted.Frames} frames, silence peak {muted.Data.Max():F5}");
        Check(muted.Frames >= 48000 && muted.Channels == 2 && muted.Data.All(x => x == 0), "MP3 silence");
        string m4a = At("Generated tone.m4a");
        string aac = At("Generated tone.aac");
        string wma = At("Generated tone.wma");
        CodecFixtures.Encode(m4a, 0x1610);
        VerifyTone(m4a);
        CodecFixtures.MakeAdts(m4a, aac);
        VerifyTone(aac);
        CodecFixtures.Encode(wma, 0x161);
        VerifyTone(wma);
    }

    static void VerifyTone(string path)
    {
        var pcm = WaveDecoder.Read(path);
        var middle = pcm.Data.Skip(24000).Take(48000).ToArray();
        int crossings = 0;
        for (int i = 2; i < middle.Length; i += 2)
            if (middle[i - 2] < 0 && middle[i] >= 0) crossings++;
        var ext = Path.GetExtension(path)[1..].ToUpperInvariant();
        Console.WriteLine($"      {ext} {pcm.Channels} ch, {pcm.Frames} frames, {crossings * 2} Hz, peak {middle.Max():F5}");
        Check(pcm.Frames is >= 42000 and < 62000 && pcm.Channels == 2 && middle.Max() is > .05f and < .3f &&
              Math.Abs(crossings - 500) < 5, ext + " generated tone");
    }

    static byte[] FlacPulses()
    {
        // RFC 9639. Fixed blocks of 4096 mono frames, verbatim subframes.
        // The stream only contains 12 isolated test impulses, no imported audio.
        using var output = new MemoryStream();
        output.Write("fLaC"u8);
        byte[] info = new byte[38];
        info[0] = 0x80;
        info[3] = 34;
        info[4] = info[6] = 16;
        BinaryPrimitives.WriteUInt64BigEndian(info.AsSpan(14), (48000UL << 44) | (15UL << 36) | 49152UL);
        output.Write(info);
        byte[] frame = new byte[8201];
        for (int block = 0; block < 12; block++)
        {
            frame[0] = 0xff;
            frame[1] = 0xf8;
            frame[2] = 0xca;
            frame[3] = 8;
            frame[4] = (byte)block;
            frame[5] = (byte)Remainder(frame.AsSpan(0, 5), 8, 7);
            frame[6] = 2;
            frame[7 + 200] = 16;
            BinaryPrimitives.WriteUInt16BigEndian(frame.AsSpan(8199), (ushort)Remainder(frame.AsSpan(0, 8199), 16, 0x8005));
            output.Write(frame);
        }
        return output.ToArray();

        static int Remainder(ReadOnlySpan<byte> data, int bits, int divisor)
        {
            int value = 0;
            foreach (byte b in data)
            {
                value ^= b << (bits - 8);
                for (int i = 0; i < 8; i++)
                    value = ((value << 1) ^ ((value & (1 << (bits - 1))) == 0 ? 0 : divisor)) & ((1 << bits) - 1);
            }
            return value;
        }
    }
}

using PaxTrack;
using System.Buffers.Binary;
using System.Text;

internal static partial class LibraryTests
{
    static Pcm Tone(int rate, int frames, int channels, int frequency = 1000)
    {
        var output = new Pcm(new float[frames * channels], channels);
        for (int i = 0; i < frames; i++)
        {
            float v = (float)(.25 * Math.Sin(2 * Math.PI * frequency * i / rate));
            output.Data[i * channels] = v;
            if (channels == 2) output.Data[i * channels + 1] = -.5f * v;
        }
        return output;
    }

    static byte[] Wave(int rate, int frames, int channels, int bits, bool floating, bool extended)
    {
        using var data = new MemoryStream();
        using var b = new BinaryWriter(data);
        b.Write("RIFF"u8);
        b.Write(0);
        b.Write("WAVE"u8);
        b.Write("JUNK"u8);
        b.Write(3);
        b.Write(0); // Three bytes of metadata and one byte of padding
        b.Write("fmt "u8);
        b.Write(extended ? 40 : 16);
        ushort tag = (ushort)(floating ? 3 : 1);
        b.Write(extended ? (ushort)0xfffe : tag);
        b.Write((ushort)channels);
        b.Write(rate);
        b.Write(rate * channels * bits / 8);
        b.Write((ushort)(channels * bits / 8));
        b.Write((ushort)bits);
        if (extended)
        {
            b.Write((ushort)22);
            b.Write((ushort)bits);
            b.Write(channels == 1 ? 4 : 3);
            b.Write(new Guid(tag, 0, 0x10, 0x80, 0, 0, 0xaa, 0, 0x38, 0x9b, 0x71).ToByteArray());
        }
        b.Write("data"u8);
        int size = frames * channels * bits / 8;
        b.Write(size);
        var pulse = new[] { 0, 64, -64, 32, -32, 127, -128, 0 };
        for (int frame = 0; frame < frames; frame++)
            for (int channel = 0; channel < channels; channel++)
            {
                int value = frame < pulse.Length ? pulse[frame] : 0;
                if (channel != 0) value /= 2;
                if (floating && bits == 64) b.Write(value / 128d);
                else if (floating) b.Write(value / 128f);
                else switch (bits)
                {
                    case 8: b.Write((byte)(128 + value)); break;
                    case 16: b.Write((short)(value << 8)); break;
                    case 24: b.Write((ushort)0); b.Write((byte)value); break;
                    case 32: b.Write(value << 24); break;
                }
            }
        if ((size & 1) == 1) b.Write((byte)0);
        b.Seek(4, SeekOrigin.Begin);
        b.Write((int)data.Length - 8);
        return data.ToArray();
    }

    static Pcm ReadTestWave(byte[] bytes)
    {
        string path = At("Test data.wav");
        File.WriteAllBytes(path, bytes);
        return WaveDecoder.Read(path);
    }

    static void WaveFormats()
    {
        foreach (bool extended in new[] { false, true })
        foreach (int channels in new[] { 1, 2 })
        foreach (var (bits, floating) in new[] { (8, false), (16, false), (24, false), (32, false), (32, true), (64, true) })
        {
            var audio = ReadTestWave(Wave(48000, 20001, channels, bits, floating, extended));
            Check(audio.Channels == channels && audio.Frames == 20001, "WAV dimensions");
            Check(audio.Data[channels] == .5f && audio.Data[2 * channels] == -.5f &&
                  audio.Data[6 * channels] == -1f && audio.Data[^1] == 0, "PCM scaling");
            if (channels == 2) Check(audio.Data[3] == .25f && audio.Data[5] == -.25f, "Stereo order");
        }
        var bytes = Wave(48000, 49, 1, 24, false, true);
        BinaryPrimitives.WriteUInt16LittleEndian(bytes.AsSpan(50, 2), 20);
        Check(ReadTestWave(bytes).Data[1] == .5f, "20 valid bits in a 24-bit container");
    }

    static Pcm ConvertRate(Pcm source, int rate, int block, bool known)
    {
        var converter = new RateConverter(rate, source.Channels, known ? source.Frames : null);
        for (int i = 0; i < source.Frames; i += block)
        {
            int n = Math.Min(block, source.Frames - i);
            converter.Add(source.Data.AsSpan(i * source.Channels, n * source.Channels));
        }
        return converter.Finish();
    }

    static void Conversion()
    {
        foreach (int rate in new[] { 8000, 11025, 22050, 32000, 44100, 48000, 88200, 96000, 192000, 43981 })
        {
            int length = rate + 13;
            var input = new Pcm(new float[length * 2], 2);
            input.Data[rate / 2 * 2] = .5f;
            input.Data[rate / 2 * 2 + 1] = -.25f;
            Pcm a = ConvertRate(input, rate, 8192, true);
            Pcm b = ConvertRate(input, rate, 193, false);
            Check(a.Frames == (int)Math.Round((double)length * 48000 / rate), $"Output length at {rate}");
            Check(a.Data.AsSpan().SequenceEqual(b.Data), $"Block-dependent resampling at {rate}");
            int peak = Array.IndexOf(a.Data, a.Data.Max()) / 2;
            Check(Math.Abs(peak - 48000d * (rate / 2) / rate) <= .5001, $"Timing shift at {rate}");
            Check(a.Data[peak * 2 + 1] == -.5f * a.Data[peak * 2], "Changed phase relationship");
            Check(ConvertRate(new Pcm([.5f], 1), rate, 1, true).Frames > 0, "Short input");
        }

        static double Rms(float[] samples) =>
            Math.Sqrt(samples.Skip(512).Take(samples.Length - 1024).Select(s => (double)s * s).Average());
        var pass = ConvertRate(Tone(96000, 96000, 1), 96000, 4096, true);
        var stop = ConvertRate(Tone(96000, 96000, 1, 32000), 96000, 4096, true);
        double delta = 20 * Math.Log10(Rms(pass.Data) * Math.Sqrt(2) / .25);
        double rejection = 20 * Math.Log10(Rms(stop.Data) / Rms(pass.Data));
        Check(Math.Abs(delta) < .05, $"1 kHz gain {delta} dB");
        Check(rejection < -65, $"32 kHz alias {rejection} dB");
        Console.WriteLine($"      96 → 48 kHz. 1 kHz gain {delta:F5} dB. 32 kHz residual {rejection:F1} dB relative to passband.");
        var longTest = Tone(44100, 44100 * 6, 2);
        Check(ConvertRate(longTest, 44100, 9000, false).Data.AsSpan().SequenceEqual(
            ConvertRate(longTest, 44100, 7, true).Data), "Variable-length accumulation or tiny reads");
    }

    static void CorruptAudio()
    {
        var wav = Wave(48000, 512, 1, 16, false, false);
        Refuse(() => ReadTestWave(wav[..^1]), "truncated WAV");
        Refuse(() => ReadTestWave(Wave(48000, 512, 3, 16, false, false)), "surround WAV");
        Refuse(() => ReadTestWave(Wave(3999, 512, 1, 16, false, false)), "invalid rate");
        Refuse(() => ReadTestWave(Wave(48000, 0, 1, 24, false, true)), "empty WAV");
        BinaryPrimitives.WriteUInt32LittleEndian(wav.AsSpan(16), uint.MaxValue);
        Refuse(() => ReadTestWave(wav), "oversized chunk");
        var ext = Wave(48000, 512, 1, 24, false, true);
        ext[56] = 9; // first byte of subtype GUID
        Refuse(() => ReadTestWave(ext), "unknown extensible subtype");
        var bad = Wave(48000, 512, 1, 32, true, false);
        foreach (float v in new[] { float.NaN, float.PositiveInfinity, -float.MaxValue })
        {
            BinaryPrimitives.WriteSingleLittleEndian(bad.AsSpan(56), v);
            Refuse(() => ReadTestWave(bad), "non-finite or corrupt float");
        }
        Refuse(() => new RateConverter(48000, 1, 48000L * 1801), "excess duration");
        Refuse(() => WaveDecoder.Read("https://example.invalid/no.wav"), "URL");
        Refuse(() => WaveDecoder.Read(@"\\not-a-server\no.wav"), "network path");
    }
}

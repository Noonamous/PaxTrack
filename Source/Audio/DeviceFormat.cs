using System;
using System.Numerics;
using System.Runtime.InteropServices;

namespace PaxTrack;

/// <summary>The shared engine's exact wire format. Channel order stays untouched.</summary>
internal readonly record struct DeviceFormat(
    int Rate, int Channels, uint Mask, bool Float, int Bytes, int Valid)
{
    private static readonly Guid Pcm = new("00000001-0000-0010-8000-00AA00389B71");
    private static readonly Guid IEEE = new("00000003-0000-0010-8000-00AA00389B71");

    internal static DeviceFormat Read(nint p)
    {
        if (p == 0) throw new NotSupportedException("No audio mix format.");
        // WAVEFORMATEX is packed. Only inspect the 22-byte WAVEFORMATEXTENSIBLE
        // tail if the supplied tag and extension size both permit it.
        int tag = (ushort)Marshal.ReadInt16(p);
        int channels = (ushort)Marshal.ReadInt16(p, 2);
        int rate = Marshal.ReadInt32(p, 4);
        int byteRate = Marshal.ReadInt32(p, 8);
        int alignment = (ushort)Marshal.ReadInt16(p, 12);
        int bits = (ushort)Marshal.ReadInt16(p, 14);
        int valid = bits;
        uint mask = 0;
        if (tag == 0xfffe)
        {
            if ((ushort)Marshal.ReadInt16(p, 16) < 22)
                throw new NotSupportedException("Incomplete Windows audio format.");
            valid = (ushort)Marshal.ReadInt16(p, 18);
            mask = unchecked((uint)Marshal.ReadInt32(p, 20));
            var subformat = Marshal.PtrToStructure<Guid>(p + 24);
            tag = subformat == IEEE ? 3 : subformat == Pcm ? 1 : 0;
        }

        if (channels is < 1 or > 32 || rate is < 32_000 or > 192_000 ||
            (mask != 0 && BitOperations.PopCount(mask) != channels) ||
            (tag == 3 && (bits != 32 || valid != 32)) ||
            (tag == 1 && (bits is not (16 or 24 or 32) || valid < 16 || valid > bits)) ||
            tag is not (1 or 3) || alignment != channels * (bits / 8) || byteRate != alignment * rate)
            throw new NotSupportedException("Unsupported shared audio format. Try 48 kHz PCM in Windows.");
        return new DeviceFormat(rate, channels, mask, tag == 3, bits / 8, valid);
    }

    internal OutputDevice Describe(string id, string name) =>
        new(id, name, Channels, Rate) { ChannelMask = Mask };

    // Inputs are normalized by OutputRate. Windows integer PCM uses signed
    // little-endian containers with unused low bits set to zero.
    internal void Pack(ReadOnlySpan<float> samples, Span<byte> target)
    {
        long scale = 1L << (Valid - 1);
        int shift = Bytes * 8 - Valid;
        int k = 0;
        foreach (float sample in samples)
        {
            long rounded = (long)Math.Round((double)sample * scale);
            int word = (int)(Math.Clamp(rounded, -scale, scale - 1) << shift);
            target[k++] = (byte)word;
            target[k++] = (byte)(word >> 8);
            if (Bytes >= 3) target[k++] = (byte)(word >> 16);
            if (Bytes == 4) target[k++] = (byte)(word >> 24);
        }
    }
}

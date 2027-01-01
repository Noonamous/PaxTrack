using System;
using System.IO;
using System.Runtime.InteropServices;
using System.Threading;

namespace PaxTrack;

internal readonly record struct SourcePeaks(float Left, float Right, float Mono)
{
    internal double Raw => Math.Max(Left, Right);

    // Match the mixer's pre-fader pan law. This is a source peak estimate,
    // deliberately independent of the live meter and time/pitch processor.
    internal double Routed(Stem stem)
    {
        if (!stem.Stereo) return Mono;
        var left = stem.Channels == 1 ? Math.Sqrt((1 - stem.Pan) / 2) : Math.Sqrt(Math.Min(1, 1 - stem.Pan));
        var right = stem.Channels == 1 ? Math.Sqrt((1 + stem.Pan) / 2) : Math.Sqrt(Math.Min(1, 1 + stem.Pan));
        return Math.Max(Left * left, Right * right);
    }
}

public sealed partial class SetLibrary
{
    internal SourcePeaks ProbeAsset(string setId, Stem stem, CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        using var input = ReadAsset(DirectoryFor(setId), stem);
        if (input.Length != CanonicalWave.Size(stem))
            throw new InvalidDataException("The saved WAV size has changed.");
        using var probe = new PeakProbe(stem.Channels, ct);
        CanonicalWave.Transfer(input, stem, probe);
        ct.ThrowIfCancellationRequested();
        return probe.Peaks;
    }

    // CanonicalWave.Transfer validates header, samples, full digest and EOF.
    // Consume its existing blocks in memory so neither a second disk pass nor
    // an additional song-sized PCM buffer is needed. Nothing is written out.
    sealed class PeakProbe(int channels, CancellationToken token) : Stream
    {
        int skip = CanonicalWave.HeaderSize;
        float left, right, mono;
        internal SourcePeaks Peaks => new(left, right, mono);

        public override void Write(ReadOnlySpan<byte> bytes)
        {
            token.ThrowIfCancellationRequested();
            if (skip > 0)
            {
                int n = Math.Min(skip, bytes.Length);
                skip -= n;
                bytes = bytes[n..];
            }
            if (bytes.Length % (channels * sizeof(float)) != 0)
                throw new InvalidDataException("Incomplete audio frame in the saved WAV.");
            var samples = MemoryMarshal.Cast<byte, float>(bytes);
            if (channels == 1)
            {
                foreach (float sample in samples)
                    mono = Math.Max(mono, Math.Abs(sample));
                left = right = mono;
                return;
            }
            for (int i = 0; i < samples.Length; i += 2)
            {
                float a = samples[i], b = samples[i + 1];
                left = Math.Max(left, Math.Abs(a));
                right = Math.Max(right, Math.Abs(b));
                mono = Math.Max(mono, Math.Abs((a + b) * .5f));
            }
        }

        public override void Write(byte[] buffer, int offset, int count) => Write(buffer.AsSpan(offset, count));
        public override bool CanWrite => true;
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override void Flush() { }
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}

using System;

namespace PaxTrack;

public sealed partial class Mixer
{
    private sealed class Click
    {
        // Construct both short, non-musical percussive sounds on the loading thread.
        private readonly float[] _ordinary = Pulse(1060, 0.62);
        private readonly float[] _accent = Pulse(1670, 0.90);

        private static float[] Pulse(double frequency, double intensity)
        {
            var wave = new float[Clock.Rate / 80];
            for (int i = 0; i < wave.Length; ++i)
            {
                double attack = Math.Min(1, (i + 1) / 16.0);
                double release = Math.Exp(-7.5 * i / wave.Length) * (1d - i / (double)wave.Length);
                wave[i] = (float)(intensity * attack * release *
                    Math.Sin((i + 1) * Math.Tau * frequency / Clock.Rate));
            }
            return wave;
        }

        // Always derive beat edges from their absolute index. Adding the rounded
        // length of each beat accumulates timing error at fractional tempos.
        public static long Edge(long beat, double period) => (long)Math.Round(beat * period);

        public static long BeatAt(long frame, double period)
        {
            long beat = (long)Math.Floor(frame / period);
            if (Edge(beat + 1, period) <= frame) ++beat;
            else if (Edge(beat, period) > frame) --beat;
            return beat;
        }

        public void Add(Span<float> output, int channels, int lane, long frame,
                        double period, int meter, float gain)
        {
            if ((uint)lane >= (uint)channels || gain <= 0) return;
            int frames = output.Length / channels;
            long beat = BeatAt(frame, period);
            for (; ; ++beat)
            {
                long relative = Edge(beat, period) - frame;
                if (relative >= frames) return;
                var wave = beat % meter == 0 ? _accent : _ordinary;
                int first = (int)Math.Max(0, -relative);
                int end = (int)Math.Min(wave.Length, frames - relative);
                int index = (int)(relative + first) * channels + lane;
                for (int i = first; i < end; ++i, index += channels)
                    output[index] += wave[i] * gain;
            }
        }
    }
}

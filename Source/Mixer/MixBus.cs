using System;
using System.Runtime.CompilerServices;
using System.Threading;

namespace PaxTrack;

public sealed partial class Mixer
{
    private const int MaxLanes = 32;
    private const int Taper = Clock.Rate * 3 / 2000; // 1.5 ms per side at a discontinuous splice
    private const int RampFrames = Clock.Rate * 3 / 1000;

    // Negative infinity at the bottom stop is an actual gate, including for the click.
    private static float Level(double db, double ceiling) =>
        double.IsFinite(db) && db > -60 ? (float)Math.Pow(10, Math.Min(db, ceiling) / 20) : 0;

    private static int Lane(int oneBased) => oneBased is >= 1 and <= MaxLanes ? oneBased - 1 : -1;
    private readonly record struct Send(int LaneIndex, bool Pair, float Left, float Right)
    {
        public bool Audible => LaneIndex >= 0 && (Left > 0 || Right > 0);

        public static Send Create(Stem stem, int sourceChannels, bool anySolo)
        {
            if (stem.Mute || (anySolo && !stem.Solo) || Lane(stem.Output) < 0 ||
                (stem.Stereo && stem.Output == MaxLanes))
                return new(-1, false, 0, 0);

            float gain = Level(stem.Db, 6);
            if (!stem.Stereo) return new(Lane(stem.Output), false, gain, 0);
            double pan = double.IsFinite(stem.Pan) ? Math.Clamp(stem.Pan, -1, 1) : 0;
            // Constant power for a mono source. A stereo source keeps its original
            // balance at the centre and only attenuates the side being panned away.
            double left = sourceChannels == 1 ? (1 - pan) * 0.5 : Math.Min(1, 1 - pan);
            double right = sourceChannels == 1 ? (1 + pan) * 0.5 : Math.Min(1, 1 + pan);
            return new(Lane(stem.Output), true, gain * (float)Math.Sqrt(left), gain * (float)Math.Sqrt(right));
        }
    }

    private sealed class Settings
    {
        public readonly Send[] Sends;
        public readonly float Master;
        public readonly int ClickLane;
        public readonly float ClickGain;
        public readonly bool Tick;
        public readonly double Period;
        public readonly int Meter;
        public readonly int LeadBeats;
        // Changes when an in-flight block could contain an old, now forbidden route.
        public readonly object Permission;

        public Settings(Song song, Pcm[] audio, Settings? previous = null)
        {
            if (!double.IsFinite(song.Bpm) || song.Bpm is < 30 or > 300 ||
                song.BeatsPerBar is < 1 or > 16 || song.CountIn is < 0 or > 4)
                throw new ArgumentException("Check the tempo, beats per bar and count-in.", nameof(song));
            Meter = song.BeatsPerBar;
            Period = Clock.Rate * 60d / (song.Bpm * song.Tempo);
            Master = Level(song.MasterDb, 0);
            Tick = song.Click;
            ClickLane = Lane(song.ClickOutput);
            ClickGain = Level(song.ClickDb, 0);
            LeadBeats = ClickLane >= 0 ? song.CountIn * Meter : 0;
            bool solo = song.Stems.Exists(stem => stem.Solo);
            bool revoke = previous == null || previous.ClickLane != ClickLane ||
                (!Tick && previous.Tick) || (ClickGain == 0 && previous.ClickGain > 0) ||
                (Master == 0 && previous.Master > 0);
            Sends = new Send[audio.Length];
            for (int i = 0; i < Sends.Length; ++i)
            {
                var send = Sends[i] = Send.Create(song.Stems[i], audio[i].Channels, solo);
                if (revoke) continue;
                var before = previous!.Sends[i];
                revoke = before.Audible && (!send.Audible || before.LaneIndex != send.LaneIndex ||
                    before.Pair != send.Pair);
            }
            Permission = revoke ? new object() : previous!.Permission;
        }
    }

    private struct Gain
    {
        private float _value, _target, _delta;
        private int _remaining;

        public void Set(float target, bool reset)
        {
            if (reset || target == 0)
            {
                _value = _target = target;
                _remaining = 0;
            }
            else if (target != _target)
            {
                _target = target;
                _remaining = RampFrames;
                _delta = (target - _value) / RampFrames;
            }
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        public float Next()
        {
            if (_remaining > 0)
                _value = --_remaining == 0 ? _target : _value + _delta;
            return _value;
        }
    }

    // Only the render thread touches ramps, envelopes and running meters.
    private sealed class MixBus
    {
        private Settings _settings;
        private Gain[] _left, _right, _committedLeft, _committedRight;
        private Gain _master, _committedMaster;
        private readonly Click _click = new();
        private readonly float[] _peaks;
        private readonly float[] _outputs = new float[MaxLanes];
        private float _masterPeak;
        private Transport? _transport;
        private Settings? _last;
        private int _channels;

        public MixBus(Song song, Pcm[] audio)
        {
            _settings = new Settings(song, audio);
            _left = new Gain[audio.Length];
            _right = new Gain[audio.Length];
            _committedLeft = new Gain[audio.Length];
            _committedRight = new Gain[audio.Length];
            _peaks = new float[audio.Length];
        }

        public Settings Mix => Volatile.Read(ref _settings);
        public void Update(Song song, Pcm[] audio) =>
            Volatile.Write(ref _settings, new Settings(song, audio, Mix));

        private bool HasMeters(Transport transport) =>
            ReferenceEquals(Volatile.Read(ref _transport), transport) &&
            ReferenceEquals(Volatile.Read(ref _last)?.Permission, Mix.Permission);

        public float MasterPeak(Transport transport) => HasMeters(transport) ? Volatile.Read(ref _masterPeak) : 0;
        public float StemPeak(Transport transport, int i) =>
            (uint)i < (uint)_peaks.Length && HasMeters(transport) ? Volatile.Read(ref _peaks[i]) : 0;
        public float LanePeak(Transport transport, int i) =>
            (uint)i < MaxLanes && HasMeters(transport) ? Volatile.Read(ref _outputs[i]) : 0;

        public void Begin(Transport transport, Settings settings, int frames, int channels, bool retry = false)
        {
            // Shallow buffers are preallocated. Keep the previous gain cursors until
            // the block is accepted, so a mid-pull mute can be applied retrospectively
            // without interrupting other stems or advancing their gain ramps twice.
            _committedLeft.AsSpan().CopyTo(_left);
            _committedRight.AsSpan().CopyTo(_right);
            _master = _committedMaster;
            bool reset = !ReferenceEquals(_transport, transport) || _channels != channels;
            bool change = reset || !ReferenceEquals(settings, _last);
            bool clear = retry || reset || !ReferenceEquals(settings.Permission, _last?.Permission);
            float decay = clear ? 0 : MathF.Exp(-frames * (3f / Clock.Rate));
            _masterPeak *= decay;
            for (int i = 0; i < _outputs.Length; ++i) _outputs[i] *= decay;
            for (int i = 0; i < _peaks.Length; ++i)
            {
                _peaks[i] *= decay;
                if (!change) continue;
                var send = settings.Sends[i];
                _left[i].Set(send.Left, reset);
                _right[i].Set(send.Right, reset);
            }
            if (change) _master.Set(settings.Master, reset);
        }

        public void Commit(Transport transport, Settings settings, int channels)
        {
            (_committedLeft, _left) = (_left, _committedLeft);
            (_committedRight, _right) = (_right, _committedRight);
            _committedMaster = _master;
            _channels = channels;
            Volatile.Write(ref _last, settings);
            Volatile.Write(ref _transport, transport);
        }

        [MethodImpl(MethodImplOptions.AggressiveInlining)]
        private static float Sample(float value) =>
            float.IsFinite(value) ? Math.Clamp(value, -16f, 16f) : 0;

        public void Stems(Span<float> output, int channels, Pcm[] audio, Settings settings, long frame)
        {
            int frames = output.Length / channels;
            for (int s = 0; s < audio.Length; ++s)
            {
                var send = settings.Sends[s];
                int lane = send.LaneIndex;
                // A missing half of a stereo pair silences the entire send.
                if (!send.Audible || lane + (send.Pair ? 1 : 0) >= channels) continue;
                var pcm = audio[s];
                if (frame >= pcm.Frames) continue;
                int count = Math.Min(frames, pcm.Frames - (int)frame);
                bool two = pcm.Channels == 2;
                int src = (int)frame * pcm.Channels;
                ref var left = ref _left[s];
                ref var right = ref _right[s];
                float peak = _peaks[s];
                float[] data = pcm.Data;
                for (int i = 0, dst = lane; i < count; ++i, dst += channels)
                {
                    float a = Sample(data[src++]);
                    float b = two ? Sample(data[src++]) : a;
                    if (send.Pair)
                    {
                        a *= left.Next();
                        b *= right.Next();
                        output[dst] += a;
                        output[dst + 1] += b;
                        peak = Math.Max(peak, Math.Max(Math.Abs(a), Math.Abs(b)));
                    }
                    else
                    {
                        float mono = (two ? (a + b) * 0.5f : a) * left.Next();
                        output[dst] += mono;
                        peak = Math.Max(peak, Math.Abs(mono));
                    }
                }
                _peaks[s] = peak;
            }
        }

        public void Tick(Span<float> output, int channels, Settings settings, in Cursor cursor)
        {
            if (cursor.Counting)
                _click.Add(output, channels, settings.ClickLane, cursor.CountFrame,
                    cursor.CountPeriod, cursor.CountMeter, settings.ClickGain);
            else if (settings.Tick)
                _click.Add(output, channels, settings.ClickLane, cursor.Frame,
                    settings.Period, settings.Meter, settings.ClickGain);
        }

        public static void Splice(Span<float> output, int channels, int remaining, long untilCut)
        {
            int frames = output.Length / channels;
            for (int i = 0; i < Math.Min(frames, remaining); ++i)
            {
                float gain = (Taper - remaining + i + 1) / (float)Taper;
                int offset = i * channels;
                for (int j = 0; j < channels; ++j) output[offset + j] *= gain;
            }
            if (untilCut - frames >= Taper) return;
            for (int i = (int)Math.Max(0, untilCut - Taper); i < frames; ++i)
            {
                float gain = (untilCut - i) / (float)Taper;
                int offset = i * channels;
                for (int j = 0; j < channels; ++j) output[offset + j] *= gain;
            }
        }

        public int Finish(Span<float> output, int channels)
        {
            int clipped = 0;
            float peak = _masterPeak;
            for (int i = 0; i < output.Length; i += channels)
            {
                float level = _master.Next();
                for (int j = 0; j < channels; ++j)
                {
                    float sample = output[i + j] * level;
                    float magnitude = Math.Abs(sample);
                    peak = Math.Max(magnitude, peak);
                    _outputs[j] = Math.Max(magnitude, _outputs[j]);
                    if (magnitude > 1) ++clipped;
                    output[i + j] = Math.Clamp(sample, -1f, 1f);
                }
            }
            _masterPeak = peak;
            return clipped;
        }
    }
}

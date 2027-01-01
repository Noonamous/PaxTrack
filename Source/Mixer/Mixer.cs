using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace PaxTrack;

/// <summary>
/// Sample-clocked, pull-driven mixer. Control calls build fresh snapshots on the
/// caller's thread. Render uses one shared cursor for every source, with no device
/// I/O, managed allocations, dispatcher calls, sleeps or control locks.
/// </summary>
public sealed partial class Mixer
{
    // Identity distinguishes two successive requests for the same destination.
    private sealed record Destination(int Step);

    private sealed class Transport
    {
        public readonly ProgramMap Map;
        public readonly SpanLoop Range;
        public bool Loop;
        public Destination? Request;

        private Cursor _cursor;
        private long _version;

        public Transport(ProgramMap map, Cursor cursor, SpanLoop range = default,
                         bool loop = false, Destination? queued = null)
        {
            Map = map;
            Range = range;
            _cursor = cursor;
            Loop = loop;
            Request = queued;
        }

        // The callback is the sole writer of this cursor. A transport edit replaces
        // the entire Transport atomically, so a late callback cannot undo a seek.
        public Cursor RenderCursor => _cursor;
        public void Publish(in Cursor cursor)
        {
            Interlocked.Increment(ref _version);
            _cursor = cursor;
            Interlocked.Increment(ref _version);
        }

        public Cursor Read()
        {
            var wait = new SpinWait();
            while (true)
            {
                long version = Volatile.Read(ref _version);
                if ((version & 1) == 0)
                {
                    var state = _cursor;
                    Thread.MemoryBarrier();
                    if (version == Volatile.Read(ref _version)) return state;
                }
                wait.SpinOnce();
            }
        }
    }

    private readonly object _edit = new();
    private Transport? _transport;
    private int _rendering;
    private bool _smoothSplices = true;
    private long _clips, _overruns, _callbacks, _frames, _interruptions, _badBuffers, _reentry, _rebuilt;
    private Transport? Current => Volatile.Read(ref _transport);
    private void Install(Transport next) => Volatile.Write(ref _transport, next);

    public bool Playing => Current?.Read().Running ?? false;
    public bool Ended => Current?.Read().Ended ?? false;
    public long Position => Current?.Read().Source ?? 0;
    public int StepIndex => Current?.Read().Step ?? -1;
    public int Pass => Current?.Read().Pass ?? 1;
    public long LoopCount => Current?.Read().Loops ?? 0;
    public long RangeStart => Current?.Range.SourceStart ?? 0;
    public long RangeEnd => Current?.Range.SourceEnd ?? 0;
    public int Queued => Current is { } t ? Volatile.Read(ref t.Request)?.Step ?? -1 : -1;
    public long Clipped => Interlocked.Read(ref _clips);
    public long Overruns => Interlocked.Read(ref _overruns);
    public long Callbacks => Interlocked.Read(ref _callbacks);
    public long RenderedFrames => Interlocked.Read(ref _frames);
    public long InterruptedBlocks => Interlocked.Read(ref _interruptions);
    public long RebuiltBlocks => Interlocked.Read(ref _rebuilt);
    public long InvalidBuffers => Interlocked.Read(ref _badBuffers);
    public long ConcurrentCallbacks => Interlocked.Read(ref _reentry);
    public void ResetClips() => Interlocked.Exchange(ref _clips, 0);

    public bool SmoothSplices
    {
        get => Volatile.Read(ref _smoothSplices);
        set => Volatile.Write(ref _smoothSplices, value);
    }

    public bool Loop
    {
        get => Current is { } t && Volatile.Read(ref t.Loop);
        set
        {
            lock (_edit)
                if (Current is { } t) Volatile.Write(ref t.Loop, value);
        }
    }

    public int CountRemaining
    {
        get
        {
            var c = Current?.Read() ?? default;
            return c.Counting ? c.CountBeats - (int)Click.BeatAt(c.CountFrame, c.CountPeriod) : 0;
        }
    }

    public double BeatPosition
    {
        get
        {
            if (Current is not { } t) return 0;
            var c = t.Read();
            double period = c.Counting ? c.CountPeriod : t.Map.Bus.Mix.Period;
            long frame = c.Counting ? c.CountFrame : c.Frame;
            long beat = Click.BeatAt(frame, period);
            long start = Click.Edge(beat, period);
            double fraction = (frame - start) / (double)(Click.Edge(beat + 1, period) - start);
            return beat + fraction - (c.Counting ? c.CountBeats : 0);
        }
    }

    public float MasterPeak => Current is { } t && t.Read().Running ? t.Map.Bus.MasterPeak(t) : 0;

    public float Peak(int stemIndex) =>
        Current is { } t && t.Read().Running ? t.Map.Bus.StemPeak(t, stemIndex) : 0;

    public float OutputPeak(int zeroBasedChannel) =>
        Current is { } t && t.Read().Running ? t.Map.Bus.LanePeak(t, zeroBasedChannel) : 0;

    public void Load(Song song, IReadOnlyList<Pcm> audio)
    {
        lock (_edit)
        {
            var map = new ProgramMap(song, audio);
            var cursor = new Cursor();
            cursor.Cue(map, default);
            Install(new Transport(map, cursor));
            ResetClips();
        }
    }

    public void Update(Song song)
    {
        ArgumentNullException.ThrowIfNull(song);
        lock (_edit)
        {
            if (Current is not { } t) return;
            t.Map.CheckUpdate(song);
            t.Map.Bus.Update(song, t.Map.Audio);
        }
    }

    public void Play(bool countIn = false)
    {
        lock (_edit)
        {
            if (Current is not { } t) return;
            var c = t.Read();
            if (c.Running) return;
            if (c.Ended) c.Cue(t.Map, t.Range);
            var mix = t.Map.Bus.Mix;
            if (countIn && mix.LeadBeats > 0)
            {
                c.CountPeriod = mix.Period;
                c.CountMeter = mix.Meter;
                c.CountBeats = mix.LeadBeats;
                c.CountFrame = 0;
                c.CountEnd = Click.Edge(mix.LeadBeats, mix.Period);
            }
            c.Running = true;
            Install(new Transport(t.Map, c, t.Range, t.Loop, Volatile.Read(ref t.Request)));
        }
    }

    public void Pause()
    {
        lock (_edit)
        {
            if (Current is not { } t) return;
            var c = t.Read();
            if (!c.Running) return;
            c.Running = false;
            c.CountFrame = c.CountEnd = 0;
            Install(new Transport(t.Map, c, t.Range, t.Loop, Volatile.Read(ref t.Request)));
        }
    }

    public void Stop()
    {
        lock (_edit)
        {
            if (Current is not { } t) return;
            var c = new Cursor();
            c.Cue(t.Map, t.Range);
            Install(new Transport(t.Map, c, t.Range, t.Loop));
        }
    }

    public void Seek(long frame)
    {
        lock (_edit)
        {
            if (Current is not { } t) return;
            MoveTo(t, frame, -1);
        }
    }

    public void Jump(int stepIndex)
    {
        lock (_edit)
        {
            if (Current is not { } t) return;
            if ((uint)stepIndex >= (uint)t.Map.Order.Length)
                throw new ArgumentOutOfRangeException(nameof(stepIndex));
            MoveTo(t, t.Map.Regions[t.Map.Order[stepIndex].Region].SourceStart, stepIndex);
        }
    }

    private void MoveTo(Transport t, long source, int step)
    {
        var c = t.Read();
        c.Place(t.Map, source, step < 0 ? c.Step : step);
        var range = t.Range.Contains(c.Source) && c.Frame >= t.Range.Start && c.Frame < t.Range.End
            ? t.Range : default;
        Install(new Transport(t.Map, c, range, t.Loop));
    }

    public void Queue(int stepIndex)
    {
        lock (_edit)
        {
            if (Current is not { } t) return;
            if (stepIndex < -1 || stepIndex >= t.Map.Order.Length)
                throw new ArgumentOutOfRangeException(nameof(stepIndex));
            if (!t.Range.Active || stepIndex == -1)
                Volatile.Write(ref t.Request, stepIndex < 0 ? null : new Destination(stepIndex));
        }
    }

    public void SetRange(long start, long end)
    {
        lock (_edit)
        {
            if (Current is not { } t) return;
            if (start < 0 || start >= end || end > t.Map.SourceLength || t.Map.At(start) >= t.Map.At(end))
                throw new ArgumentOutOfRangeException(nameof(start), "Select a nonempty A–B range inside the timeline.");
            var c = t.Read();
            var range = new SpanLoop(start, end, t.Map.At(start), t.Map.At(end));
            if (!range.Contains(c.Source) || c.Frame < range.Start || c.Frame >= range.End)
                c.Place(t.Map, start);
            Install(new Transport(t.Map, c, range, t.Loop));
        }
    }

    public void ClearRange()
    {
        lock (_edit)
        {
            if (Current is not { } t || !t.Range.Active) return;
            Install(new Transport(t.Map, t.Read(), default, t.Loop));
        }
    }

    public void Render(Span<float> output, int channels)
    {
        long start = Stopwatch.GetTimestamp();
        output.Clear();
        if (channels is < 1 or > MaxLanes || output.Length % channels != 0)
        {
            Interlocked.Increment(ref _badBuffers);
            return;
        }
        if (output.IsEmpty) return;
        if (Interlocked.CompareExchange(ref _rendering, 1, 0) != 0)
        {
            Interlocked.Increment(ref _reentry);
            return;
        }
        try
        {
            if (Current is not { } t) return;
            var origin = t.RenderCursor;
            if (!origin.Running) return;
            int frames = output.Length / channels;
            var bus = t.Map.Bus;
            var mix = bus.Mix;
            var request = Volatile.Read(ref t.Request);
            bool smooth = SmoothSplices;
            bool loop = Volatile.Read(ref t.Loop);
            Cursor cursor;
            int produced, clips;
            bool consumeQueue;
            for (int attempt = 0; ; ++attempt)
            {
                cursor = origin;
                bus.Begin(t, mix, frames, channels, attempt != 0);
                produced = RenderBlock(output, channels, t, mix, ref cursor, smooth, loop,
                    request?.Step ?? -1, out consumeQueue);
                clips = bus.Finish(output, channels);
                var latest = bus.Mix;
                if (attempt != 0 || !ReferenceEquals(t, Current) ||
                    ReferenceEquals(mix.Permission, latest.Permission)) break;
                // One bounded retry keeps unaffected stems continuous when a mute,
                // route closure or solo edit arrives in the middle of a callback.
                output.Clear();
                mix = latest;
                Interlocked.Increment(ref _rebuilt);
            }
            if (consumeQueue) Interlocked.CompareExchange(ref t.Request, null, request);
            bus.Commit(t, mix, channels);
            t.Publish(cursor);
            if (!ReferenceEquals(t, Current) || !ReferenceEquals(mix.Permission, bus.Mix.Permission))
            {
                // Never hand out a stale block after disallowing a route or seeking.
                output.Clear();
                Interlocked.Increment(ref _interruptions);
            }
            else if (clips > 0) Interlocked.Add(ref _clips, clips);
            Interlocked.Add(ref _frames, produced);
            Interlocked.Increment(ref _callbacks);
            if ((Stopwatch.GetTimestamp() - start) * (double)Clock.Rate > frames * (double)Stopwatch.Frequency)
                Interlocked.Increment(ref _overruns);
        }
        catch
        {
            output.Clear();
            throw;
        }
        finally
        {
            Volatile.Write(ref _rendering, 0);
        }
    }
}

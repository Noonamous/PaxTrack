using System;

namespace PaxTrack;

public sealed partial class Mixer
{
    // A callback can span any number of section edges. Split only at those edges,
    // preserving the remaining output space and the same source frame for every send.
    private static int RenderBlock(Span<float> output, int channels, Transport t, Settings mix,
                                   ref Cursor c, bool smooth, bool loop, int queued, out bool consumeQueue)
    {
        consumeQueue = false;
        var map = t.Map;
        var bus = map.Bus;
        var range = t.Range;
        int remaining = output.Length / channels;
        int written = 0;
        if (c.Counting)
        {
            int prefix = (int)Math.Min(c.CountEnd - c.CountFrame, remaining);
            bus.Tick(output[..(prefix * channels)], channels, mix, c);
            c.CountFrame += prefix;
            written += prefix;
            remaining -= prefix;
        }

        while (remaining > 0 && c.Running)
        {
            var region = map.Regions[c.Region];
            long boundary = range.Active ? Math.Min(region.End, range.End) : region.End;
            long distance = boundary - c.Frame;
            if (distance <= 0) throw new InvalidOperationException("The playback range cannot advance.");
            int frames = (int)Math.Min(remaining, distance);
            var slice = output.Slice(written * channels, frames * channels);
            bus.Stems(slice, channels, map.Audio, mix, c.Frame);
            if (smooth)
            {
                long untilCut = long.MaxValue;
                if (distance - frames < Taper)
                {
                    var preview = c;
                    preview.Frame = boundary;
                    Boundary(map, range, loop, queued, ref preview);
                    if (preview.Running && preview.Frame != boundary && WideEnough(region, range))
                        untilCut = distance;
                }
                if (c.FadeIn > 0 || untilCut != long.MaxValue)
                    MixBus.Splice(slice, channels, c.FadeIn, untilCut);
            }

            bus.Tick(slice, channels, mix, c);
            c.FadeIn = Math.Max(0, c.FadeIn - frames);
            c.Advance(map, frames, range);
            written += frames;
            remaining -= frames;
            if (c.Frame != boundary) continue;

            Boundary(map, range, loop, queued, ref c);
            if (queued >= 0)
            {
                consumeQueue = true;
                queued = -1;
            }
            if (smooth && c.Running && c.Frame != boundary && WideEnough(map.Regions[c.Region], range))
                c.FadeIn = Taper;
        }
        return written;
    }

    private static bool WideEnough(Region region, SpanLoop range) =>
        region.End - region.Start >= Taper * 4 && (!range.Active || range.End - range.Start >= Taper * 4);

    // Pure transition logic shared with the taper look-ahead. No wall clock or timers.
    private static void Boundary(ProgramMap map, SpanLoop range, bool loop, int queued, ref Cursor c)
    {
        var region = map.Regions[c.Region];
        if (range.Active)
        {
            if (c.Frame >= range.End)
            {
                c.Place(map, range.SourceStart);
                ++c.Loops;
            }
            else c.Place(map, region.SourceEnd);
            return;
        }

        int step = queued;
        int pass = 1;
        if (step < 0)
        {
            if (loop)
            {
                int held = c.Pass;
                c.Place(map, region.SourceStart, c.Step);
                c.Pass = held;
                ++c.Loops;
                return;
            }

            if (c.Step < 0) step = map.ReturnStep[c.Region];
            else if (c.Pass < map.Order[c.Step].Passes)
            {
                step = c.Step;
                pass = c.Pass + 1;
                ++c.Loops;
            }
            else step = c.Step + 1;
        }

        if (step < 0 || step >= map.Order.Length)
        {
            c.Source = region.SourceEnd;
            c.Frame = region.End;
            c.Ended = true;
            c.Running = false;
            return;
        }

        c.Place(map, map.Regions[map.Order[step].Region].SourceStart, step);
        c.Pass = pass;
    }
}

using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Threading;

namespace PaxTrack;

// An explicit allow list. No model object or saved identifier crosses the boundary.
internal sealed record StageSignal(
    string Song, string Section, string Cue, string? NextSection, string NextReason,
    string Transport, bool Armed, long SourceFrame, long SourceFrames, int SourceRate,
    double Tempo, double Bpm, int BeatsPerBar, int Beat, int CountRemaining,
    int? Step, int Pass, int Passes, int? QueuedStep, bool SectionLoop,
    long? RangeStartFrame, long? RangeEndFrame, long Wraps);

internal sealed record StageEnvelope(
    string Protocol, int Version, string Session, long Sequence,
    string ObservedAt, string ExpiresAt, StageSignal Display)
{
    internal const string Name = "paxtrack.stage";
    internal const int MaxBytes = 65_536;
    internal const int TtlMs = 2000;
    internal const string UtcFormat = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";
    internal static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false,
        MaxDepth = 4
    };

    internal static StageEnvelope At(string id, long sequence, StageSignal display, DateTime atUtc) =>
        new(Name, 1, id, sequence, atUtc.ToString(UtcFormat, CultureInfo.InvariantCulture),
            atUtc.AddMilliseconds(TtlMs).ToString(UtcFormat, CultureInfo.InvariantCulture), display);
}

// The only contact with the mixer is a passive copy of its published cursor.
// The helper lives here to use the same boundary rules as the render path.
public sealed partial class Mixer
{
    internal StageSignal StageStatus(Song song, bool armed)
    {
        var t = Current ?? throw new InvalidOperationException("Load a song before sharing stage cues.");
        var map = t.Map;
        if (map.SongId != song.Id || map.SourceLength != song.Frames || map.Tempo != song.Tempo ||
            map.Regions.Length != song.Sections.Count)
            throw new InvalidOperationException("Load the current song before sharing cues.");
        var c = t.Read();
        var region = map.Regions[c.Region];
        var section = song.Sections[c.Region];
        if (region.SourceStart != section.Start)
            throw new InvalidOperationException("Reload the section order before sharing cues.");
        var range = t.Range;
        int queued = Volatile.Read(ref t.Request)?.Step ?? -1;
        bool loop = Volatile.Read(ref t.Loop);
        int passes = c.Step >= 0 ? map.Order[c.Step].Passes : 1;
        string? next = null;
        string reason = "none";
        if (!c.Ended)
        {
            var preview = c;
            preview.Running = true;
            preview.Frame = range.Active ? Math.Min(region.End, range.End) : region.End;
            Boundary(map, range, loop, queued, ref preview);
            if (preview.Running)
            {
                next = song.Sections[preview.Region].Name;
                reason = range.Active ? (preview.Loops > c.Loops ? "range" : "source") :
                    queued >= 0 ? "queue" : loop ? "hold" : c.Step < 0 ? "return" :
                    c.Pass < passes ? "repeat" : "order";
            }
        }
        var mix = t.Map.Bus.Mix;
        int meter = c.Counting ? c.CountMeter : mix.Meter;
        double period = c.Counting ? c.CountPeriod : mix.Period;
        long beatIndex = Click.BeatAt(c.Counting ? c.CountFrame : c.Frame, period);
        string state = c.Ended ? "ended" : !c.Running ? "stationary" : c.Counting ? "countIn" : "playing";
        return new StageSignal(song.Title, section.Name, section.Cue, next, reason, state, armed,
            c.Source, map.SourceLength, Clock.Rate, map.Tempo, Math.Round(Clock.Rate * 60d / period, 6),
            meter, (int)(beatIndex % meter) + 1, c.Counting ? c.CountBeats - (int)beatIndex : 0,
            c.Step >= 0 ? c.Step + 1 : null, c.Pass, passes, queued >= 0 ? queued + 1 : null,
            loop && !range.Active, range.Active ? range.SourceStart : null, range.Active ? range.SourceEnd : null, c.Loops);
    }
}

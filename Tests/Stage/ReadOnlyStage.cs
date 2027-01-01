// Standalone receiver sample for .NET 10 on Windows.
// No dependency on PaxTrack, a media decoder, a network, or a controller.
using System;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ExampleReceiver;

internal sealed record StageDisplay(
    string Song, string Section, string Cue, string? NextSection, string NextReason,
    string Transport, bool Armed, long SourceFrame, long SourceFrames, int SourceRate,
    double Tempo, double Bpm, int BeatsPerBar, int Beat, int CountRemaining,
    int? Step, int Pass, int Passes, int? QueuedStep, bool SectionLoop,
    long? RangeStartFrame, long? RangeEndFrame, long Wraps);

internal sealed class ReadOnlyStage
{
    const int Limit = 65_536;
    const string Format = "yyyy-MM-dd'T'HH:mm:ss.fff'Z'";
    static readonly JsonSerializerOptions Options = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectNullableAnnotations = true, RespectRequiredConstructorParameters = true,
        AllowDuplicateProperties = false, MaxDepth = 4
    };
    sealed record Sample(string Protocol, int Version, string Session, long Sequence,
        string ObservedAt, string ExpiresAt, StageDisplay Display);
    Sample? last;
    long receivedAt;

    // Pass only a trusted, locally configured path. Do not discover a file using data in a snapshot.
    // Re-open the file on every poll. Clear the display on null, including on a sharing violation.
    public StageDisplay? Poll(string file)
    {
        try
        {
            if (!Path.IsPathFullyQualified(file) ||
                Path.GetFileName(file) != "status-v1.json" ||
                Path.GetPathRoot(file) is not {Length: 3} root || root[1] != ':' ||
                file.AsSpan(2).Contains(':') ||
                new DriveInfo(root).DriveType is not (DriveType.Fixed or DriveType.Removable))
                return null;
            string full = Path.GetFullPath(file);
            for (string? current = full; current != null; current = Path.GetDirectoryName(current))
                if ((File.GetAttributes(current) & (FileAttributes.ReparsePoint | FileAttributes.Device | FileAttributes.Offline)) != 0)
                    return null;
            using var input = new FileStream(full, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            if (input.Length is < 1 or > Limit) return null;
            byte[] bytes = new byte[input.Length];
            input.ReadExactly(bytes);
            return Accept(bytes, DateTimeOffset.UtcNow);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return null;
        }
    }

    // This validates display data. A local file does not establish the identity of its publisher.
    public StageDisplay? Accept(ReadOnlySpan<byte> bytes, DateTimeOffset now)
    {
        if (bytes.Length is < 1 or > Limit) return null;
        Sample? sample;
        try { sample = JsonSerializer.Deserialize<Sample>(bytes, Options); }
        catch (JsonException) { return null; }
        if (sample is not {Protocol: "paxtrack.stage", Version: 1, Sequence: >= 1 and <= 9_007_199_254_740_991} ||
            !Guid.TryParseExact(sample.Session, "N", out var session) || session.ToString("N") != sample.Session ||
            !Utc(sample.ObservedAt, out var observed) || !Utc(sample.ExpiresAt, out var expires) ||
            expires - observed != TimeSpan.FromSeconds(2) || observed > now || expires <= now) return null;

        var d = sample.Display;
        if (!Label(d.Song) || !Label(d.Section) || d.Cue.Length > 4096 ||
            Array.Exists(d.Cue.ToCharArray(), c => char.IsControl(c) && c is not ('\t' or '\r' or '\n')) ||
            d.NextSection != null && !Label(d.NextSection) ||
            (d.NextSection == null) != (d.NextReason == "none") ||
            d.NextReason is not ("none" or "queue" or "source" or "range" or "hold" or "return" or "repeat" or "order") ||
            d.Transport is not ("countIn" or "playing" or "ended" or "stationary") ||
            d.SourceRate != 48000 || d.SourceFrames is < 1 or > 86_400_000 ||
            d.SourceFrame < 0 || d.SourceFrame > d.SourceFrames ||
            d.Tempo is < .8 or > 1.2 || d.Bpm is < 24 or > 360 ||
            d.BeatsPerBar is < 1 or > 16 || d.Beat < 1 || d.Beat > d.BeatsPerBar ||
            d.CountRemaining < 0 || d.CountRemaining > d.BeatsPerBar * 4 ||
            (d.Transport == "countIn") != (d.CountRemaining > 0) ||
            d.Step is < 1 or > 512 || d.QueuedStep is < 1 or > 512 ||
            d.Passes is < 1 or > 32 || d.Pass < 1 || d.Pass > d.Passes ||
            d.Wraps is < 0 or > 9_007_199_254_740_991 ||
            (d.RangeStartFrame == null) != (d.RangeEndFrame == null) ||
            d.RangeStartFrame < 0 || d.RangeEndFrame <= d.RangeStartFrame || d.RangeEndFrame > d.SourceFrames ||
            d.RangeEndFrame != null && (d.SectionLoop || d.QueuedStep != null) ||
            d.NextReason == "queue" && d.QueuedStep == null ||
            d.NextReason == "hold" && !d.SectionLoop ||
            d.NextReason == "repeat" && d.Pass >= d.Passes ||
            d.Transport == "ended" && d.NextSection != null)
            return null;

        if (last != null)
        {
            if (string.CompareOrdinal(last.ObservedAt, sample.ObservedAt) > 0) return null;
            if (last.Session == sample.Session)
            {
                if (sample.Sequence < last.Sequence) return null;
                if (sample.Sequence == last.Sequence)
                    return sample == last && Stopwatch.GetElapsedTime(receivedAt) < TimeSpan.FromSeconds(2) ? d : null;
            }
        }
        last = sample;
        receivedAt = Stopwatch.GetTimestamp();
        return d;
    }

    static bool Label(string s) => s.Length <= 256 && !string.IsNullOrWhiteSpace(s) && !Array.Exists(s.ToCharArray(), char.IsControl);

    static bool Utc(string text, out DateTimeOffset value) => DateTimeOffset.TryParseExact(text, Format,
        CultureInfo.InvariantCulture, DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal, out value);
}

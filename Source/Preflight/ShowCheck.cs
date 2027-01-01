using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;

namespace PaxTrack;

public sealed record CheckReport(IReadOnlyList<string> Errors, IReadOnlyList<string> Warnings,
    int UniqueFiles, long AudioBytes, bool SharedGuide);

/// <summary>
/// Read-only, whole-set review. Call on a worker while the supplied set is stable.
/// A report is never permission to start a device. Cancellation produces no report.
/// </summary>
public static class ShowCheck
{
    /// <summary>Apply the same per-song preparation budget in review and at load.</summary>
    public static string? PreparationProblem(Song song)
    {
        long required = PreparationBytes(song);
        long budget = Math.Min(6L << 30, GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / 2);
        return required > budget
            ? $"Preparing “{song.Title}” needs about {required / (1024 * 1024):N0} MB. Use shorter stems or reduce the track count."
            : null;
    }

    internal static long PreparationBytes(Song song)
    {
        // Keep one processed PCM array and one peak envelope per decoded key.
        // Allow two additional source-sized buffers for decode and processing.
        var seen = new HashSet<(string File, int Shift)>();
        long stored = 0;
        long largest = 0;
        checked
        {
            foreach (var stem in song.Stems)
            {
                if (!seen.Add((stem.File, stem.Role == "Music" ? song.Semitones : 0))) continue;
                long frames = (long)Math.Round(stem.Frames / song.Tempo);
                stored += frames * stem.Channels * sizeof(float);
                stored += (stem.Frames + 127) / 128 * sizeof(float);
                largest = Math.Max(largest, stem.Frames * stem.Channels * sizeof(float));
            }
            return stored + 2 * largest;
        }
    }

    public static CheckReport Inspect(TrackSet set, SetLibrary library, int channels, CancellationToken ct)
    {
        ArgumentNullException.ThrowIfNull(set);
        ArgumentNullException.ThrowIfNull(library);
        ct.ThrowIfCancellationRequested();

        var errors = new List<string>();
        var warnings = new List<string>();
        var shared = new List<string>();
        int verified = 0;
        long bytes = 0;
        CheckReport Result()
        {
            ct.ThrowIfCancellationRequested();
            warnings.InsertRange(0, shared);
            return new(errors.AsReadOnly(), warnings.AsReadOnly(), verified, bytes, shared.Count > 0);
        }

        if (channels is < 1 or > 32)
        {
            errors.Add("Select a device with 1 to 32 output channels.");
            return Result();
        }

        // Validate the entire manifest before resolving any filename. This also
        // enforces consistent lengths and formats on duplicate references.
        try { SetRules.Validate(set); }
        catch (InvalidDataException ex)
        {
            errors.Add(LocateInvalidMetadata(set, ex.Message, ct));
            return Result();
        }
        if (set.Songs.Count == 0)
        {
            errors.Add("Add a song before arming this set.");
            return Result();
        }

        var cache = new Dictionary<string, (SourcePeaks Peaks, string? Issue)>(StringComparer.Ordinal);
        foreach (var song in set.Songs)
        {
            ct.ThrowIfCancellationRequested();
            var music = new HashSet<int>();
            var guide = new HashSet<int>();
            var routed = new HashSet<int>();
            var open = new HashSet<int>();
            bool solo = song.Stems.Any(stem => stem.Solo);
            bool metronome = song.Click || song.CountIn > 0;
            bool tickIsValid = song.ClickOutput >= 1 && song.ClickOutput <= channels;
            bool hasOutput = false;
            bool mediaFailed = false;
            string label = $"“{song.Title}”";

            if (PreparationProblem(song) is string problem) errors.Add(problem);

            for (int index = 0; index < song.Sections.Count; index++)
            {
                var section = song.Sections[index];
                long end = index + 1 < song.Sections.Count ? song.Sections[index + 1].Start : song.Frames;
                if (Math.Round(end / song.Tempo) <= Math.Round(section.Start / song.Tempo))
                    errors.Add($"{label} needs more space after the “{section.Name}” marker at this tempo.");
            }

            if (metronome)
            {
                if (!tickIsValid)
                    errors.Add($"{label} needs a click output from 1 to {channels} for the click or count-in.");
                else
                    guide.Add(song.ClickOutput);
                if (song.ClickDb <= -60)
                    warnings.Add($"{label} has the click fader at silence. Check the count-in and metronome.");
                else if (song.ClickDb > -6)
                    warnings.Add($"{label} has a click level above −6 dB. Check the monitor level.");
            }

            if (song.MasterDb <= -60)
                warnings.Add($"{label} has a muted master.");
            if (solo)
                warnings.Add($"{label} has solo enabled on {Names(song.Stems.Where(s => s.Solo))}.");
            if (song.Stems.Any(s => s.Output == 0))
                warnings.Add($"{label} has output off for {Names(song.Stems.Where(s => s.Output == 0))}.");

            var shorter = song.Stems.Where(s => s.Frames < song.Frames);
            var longer = song.Stems.Where(s => s.Frames > song.Frames);
            if (shorter.Any())
                warnings.Add($"{label} has shorter stems that end in silence. Check {Names(shorter)}.");
            if (longer.Any())
                warnings.Add($"{label} ends before these stems finish. Check {Names(longer)}.");

            foreach (var stem in song.Stems)
            {
                ct.ThrowIfCancellationRequested();
                string source = $"{label}, stem “{stem.Name}”";
                bool pair = stem.Stereo;
                int last = stem.Output + (pair ? 1 : 0);
                bool validRoute = stem.Output != 0 && last <= channels;
                if (stem.Output != 0 && !validRoute)
                    errors.Add($"{source} needs channel {last}. Choose a route within channels 1 to {channels}.");

                // Include assigned but muted sends. The desk allows live changes
                // to mute, solo, pan and gain without a route change.
                bool isGuide = stem.Role is "Guide" or "Click";
                var tags = isGuide ? guide : music;
                if (validRoute)
                {
                    tags.Add(stem.Output);
                    routed.Add(stem.Output);
                    if (pair) { tags.Add(last); routed.Add(last); }
                }

                if (!cache.TryGetValue(stem.File, out var result))
                {
                    try
                    {
                        var peaks = library.ProbeAsset(set.Id, stem, ct);
                        bytes += CanonicalWave.Size(stem);
                        ++verified;
                        result = (peaks, null);
                    }
                    catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException)
                    {
                        // Do not display file paths from lower-level I/O messages.
                        result = (default, ex switch
                        {
                            FileNotFoundException or DirectoryNotFoundException => "audio is missing",
                            InvalidDataException or EndOfStreamException => "audio is damaged or changed",
                            _ => "audio could not be read"
                        });
                    }
                    cache.Add(stem.File, result);
                }

                if (result.Issue != null)
                {
                    errors.Add($"{source} {result.Issue}. Replace the audio or restore a backup.");
                    mediaFailed = true;
                    continue;
                }

                var peaksForSend = result.Peaks;
                double peak = peaksForSend.Routed(stem);
                if (peaksForSend.Raw == 0)
                    warnings.Add($"{source} contains only silence.");
                else if (peak == 0 && validRoute)
                    warnings.Add($"{source} is silent on this route. Check the pan or mono downmix.");
                if (peaksForSend.Raw > 1)
                    warnings.Add($"{source} exceeds 0 dBFS before mixing. Check its level.");
                else if (stem.Db > 0)
                    warnings.Add($"{source} is boosted above unity. Check headroom in rehearsal.");

                if (!validRoute || stem.Mute || (solo && !stem.Solo) || stem.Db <= -60 || peak <= 0) continue;
                hasOutput = true;
                // Detect a routed channel with no eligible send. A stereo pair
                // stays assigned at both ends even when a source is hard-panned.
                open.Add(stem.Output);
                if (pair) open.Add(last);
            }

            int[] crossed = guide.Intersect(music).Order().ToArray();
            if (crossed.Length > 0)
                shared.Add($"{label} shares {Lanes(crossed)} between music and guide, click or count-in. Check monitor isolation.");

            if (!mediaFailed && song.MasterDb > -60)
            {
                if (!hasOutput && !(song.Click && tickIsValid && song.ClickDb > -60))
                    warnings.Add($"{label} has no audible send during the song. Check mute, solo, faders and routes.");
                else
                {
                    if (song.Click && tickIsValid && song.ClickDb > -60) open.Add(song.ClickOutput);
                    int[] quiet = routed.Except(open).Order().ToArray();
                    if (quiet.Length > 0)
                        warnings.Add($"{label} has no active stem on {Lanes(quiet)}. Check the channel mix.");
                }
            }
        }

        return Result();
    }

    static string Lanes(int[] lanes) =>
        (lanes.Length == 1 ? "channel " : "channels ") + string.Join(", ", lanes);

    static string Names(IEnumerable<Stem> stems)
    {
        var labels = stems.Select(s => $"“{s.Name}”").ToList();
        return string.Join(", ", labels.Take(4)) + (labels.Count > 4 ? $" and {labels.Count - 4} more" : "");
    }

    // A normal set incurs just the one full SetRules.Validate pass. On a bad
    // document, narrow the failure to a song or stem before showing a repair hint.
    static string LocateInvalidMetadata(TrackSet set, string defaultMessage, CancellationToken ct)
    {
        if (set.Songs is not { Count: <= 256 } || set.Version != 1 || !SetRules.IsId(set.Id))
            return defaultMessage;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        var assets = new Dictionary<string, Stem>(StringComparer.Ordinal);
        for (int index = 0; index < set.Songs.Count; index++)
        {
            ct.ThrowIfCancellationRequested();
            var song = set.Songs[index];
            string title = Display(song?.Title, $"Song {index + 1}");
            if (song == null || !ids.Add(song.Id)) return $"{title}. {defaultMessage}";
            if (song.Stems is { Count: <= 64 })
            {
                var stems = new HashSet<string>(StringComparer.Ordinal);
                for (int n = 0; n < song.Stems.Count; n++)
                {
                    var stem = song.Stems[n];
                    string label = $"{title}, stem {Display(stem?.Name, (n + 1).ToString())}";
                    if (stem == null || !stems.Add(stem.Id))
                        return $"{label}. {defaultMessage}";
                    try { SetRules.Validate(new TrackSet { Songs = [new Song { Stems = [stem] }] }); }
                    catch (InvalidDataException ex) { return $"{label}. {ex.Message}"; }
                    if (assets.TryGetValue(stem.File, out var previous) &&
                        (stem.Frames != previous.Frames || stem.Channels != previous.Channels))
                        return $"{label}. {defaultMessage}";
                    assets[stem.File] = stem;
                }
            }
            try { SetRules.Validate(new TrackSet { Songs = [song] }); }
            catch (InvalidDataException ex) { return $"{title}. {ex.Message}"; }
        }
        return defaultMessage;
    }

    static string Display(string? value, string fallback) =>
        string.IsNullOrWhiteSpace(value) || value.Length > 256 || value.Any(char.IsControl) ? fallback : $"“{value}”";
}

using System;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.IO;
using System.Text;

namespace PaxTrack;

internal static class SetRules
{
    public const int MaxSeconds = 30 * 60;
    public const int MaxFrames = MaxSeconds * Clock.Rate;
    public const int MaxManifest = 8 * 1024 * 1024;

    static void Require([DoesNotReturnIf(false)] bool valid, string reason)
    {
        if (!valid) throw new InvalidDataException(reason);
    }

    public static bool IsId(string? id) =>
        id is { Length: 32 } && id.AsSpan().IndexOfAnyExcept("0123456789abcdef") < 0;

    public static string Id(string id)
    {
        Require(IsId(id), "The set identifier is invalid.");
        return id;
    }

    static void Text(string? value, string field, int limit, bool allowEmpty = true, bool multiline = false)
    {
        Require(value != null && value.Length <= limit && (allowEmpty || !string.IsNullOrWhiteSpace(value)),
            $"Check {field}. The limit is {limit:N0} characters.");
        foreach (char c in value)
            Require(!char.IsControl(c) || multiline && c is '\r' or '\n' or '\t', $"Unexpected control character in {field}.");
    }

    static bool Level(double value, double ceiling = 0) => value >= -60 && value <= ceiling;

    public static void Asset(Stem stem)
    {
        string name = stem.File;
        Require(name is { Length: 74 } && name.StartsWith("Audio/", StringComparison.Ordinal) &&
                name.EndsWith(".wav", StringComparison.Ordinal) &&
                name.AsSpan(6, 64).IndexOfAnyExcept("0123456789abcdef") < 0,
            "The saved audio reference is invalid.");
        Require(stem.Channels is 1 or 2 && stem.Frames is > 0 and <= MaxFrames,
            "Unsupported stem length or channel count.");
    }

    public static Dictionary<string, Stem> Validate(TrackSet set)
    {
        Require(set.Version == 1, "This version of PaxTrack supports set format 1 only.");
        Id(set.Id);
        Text(set.Name, "set name", 256, allowEmpty: false);
        Text(set.Notes, "set notes", 65536, multiline: true);
        Require(set.Songs is { Count: <= 256 }, "Use at most 256 songs per set.");
        var songs = new HashSet<string>(StringComparer.Ordinal);
        var audio = new Dictionary<string, Stem>(StringComparer.Ordinal);
        long textBudget = set.Notes.Length;
        foreach (Song song in set.Songs)
        {
            Require(song != null && IsId(song.Id) && songs.Add(song.Id), "Invalid or repeated song identifier.");
            Text(song.Title, "song title", 256, allowEmpty: false);
            Text(song.Key, "song key", 64);
            Text(song.Notes, "song notes", 65536, multiline: true);
            textBudget += song.Notes.Length;
            Require(song.Frames is > 0 and <= MaxFrames, "Songs must be no longer than 30 minutes.");
            Require(song.Bpm is >= 30 and <= 300 && song.BeatsPerBar is >= 1 and <= 16 &&
                    song.Tempo is >= .8 and <= 1.2 && song.Semitones is >= -5 and <= 5,
                "Check tempo, meter and pitch settings.");
            Require(song.CountIn is >= 0 and <= 4 && song.ClickOutput is >= 0 and <= 32 &&
                    Level(song.ClickDb) && Level(song.MasterDb), "Check click and master settings.");
            Require(song.Stems is { Count: <= 64 }, "Use at most 64 stems per song.");
            var stems = new HashSet<string>(StringComparer.Ordinal);
            foreach (Stem stem in song.Stems)
            {
                Require(stem != null && IsId(stem.Id) && stems.Add(stem.Id), "Invalid or repeated stem identifier.");
                Text(stem.Name, "stem name", 256, allowEmpty: false);
                Require(stem.Role is "Music" or "Rhythm" or "Guide" or "Click", "Unknown stem role.");
                Require(stem.Pan is >= -1 and <= 1 && Level(stem.Db, 6) && stem.Output is >= 0 and <= 32,
                    "Check stem level, pan and output.");
                Asset(stem);
                if (!audio.TryAdd(stem.File, stem))
                {
                    var first = audio[stem.File];
                    Require(stem.Channels == first.Channels && stem.Frames == first.Frames,
                        "Two stems refer to the same file with different lengths or channels.");
                }
            }
            Require(song.Sections is { Count: > 0 and <= 512 }, "Use 1 to 512 section markers per song.");
            long previous = -1;
            var sections = new HashSet<string>(StringComparer.Ordinal);
            foreach (Section section in song.Sections)
            {
                Require(section != null && IsId(section.Id) && sections.Add(section.Id), "Invalid or repeated section identifier.");
                Require(section.Start > previous && section.Start < song.Frames && (previous != -1 || section.Start == 0),
                    "Sections must start at zero and follow the source timeline in order.");
                Text(section.Name, "section name", 256, allowEmpty: false);
                Text(section.Cue, "guide cue", 4096, multiline: true);
                textBudget += section.Cue.Length;
                Require(textBudget <= MaxManifest, "Split this set into smaller sets before saving.");
                previous = section.Start;
            }
            Require(song.Arrangement is { Count: <= 512 }, "Use at most 512 arrangement steps per song.");
            foreach (Step step in song.Arrangement)
                Require(step != null && sections.Contains(step.SectionId) && step.Repeats is >= 1 and <= 32,
                    "Check the arrangement section references and repeat counts.");
        }

        Require(set.SelectedSongId == "" || songs.Contains(set.SelectedSongId), "The selected song is no longer in this set.");
        return audio;
    }
}

using System;
using System.Collections.Generic;
using System.Linq;

namespace PaxTrack;

public sealed partial class Mixer
{
    // All arrays below are snapshots. The UI can mutate the source Song after Load.
    // PCM arrays are shared by reference and must remain read-only through playback.
    private readonly record struct Region(long SourceStart, long SourceEnd, long Start, long End);
    private readonly record struct Take(int Region, int Passes);

    private sealed class ProgramMap
    {
        public readonly string SongId;
        public readonly string[] StemIds;
        public readonly Pcm[] Audio;
        public readonly double Tempo;
        public readonly int Semitones;
        public readonly long SourceLength;
        public readonly Region[] Regions;
        public readonly Take[] Order;
        public readonly int[] FirstStep;
        public readonly int[] ReturnStep;
        public readonly MixBus Bus;

        public ProgramMap(Song song, IReadOnlyList<Pcm> audio)
        {
            ArgumentNullException.ThrowIfNull(song);
            ArgumentNullException.ThrowIfNull(audio);
            if (song.Stems.Count != audio.Count)
                throw new ArgumentException("Load a PCM buffer for every stem in source order.", nameof(audio));
            if (!double.IsFinite(song.Tempo) || song.Tempo is < 0.8 or > 1.2)
                throw new ArgumentOutOfRangeException(nameof(song), "Tempo must be between 80% and 120%.");
            if (song.Frames is < 1 or > (1L << 48))
                throw new ArgumentOutOfRangeException(nameof(song), "The song needs a positive, representable duration.");

            SongId = song.Id;
            SourceLength = song.Frames;
            Tempo = song.Tempo;
            Semitones = song.Semitones;
            StemIds = song.Stems.Select(s => s.Id).ToArray();
            Audio = audio.ToArray();
            foreach (var pcm in Audio)
            {
                if (pcm?.Data is null || pcm.Channels is < 1 or > 2 || pcm.Data.Length % pcm.Channels != 0)
                    throw new ArgumentException("Each PCM buffer must contain complete mono or stereo frames.", nameof(audio));
            }

            var sections = song.Sections.OrderBy(s => s.Start).ToArray();
            if (sections.Length == 0)
                sections = [new Section()];
            if (sections[0].Start != 0)
                throw new ArgumentException("The first section must start at frame zero.", nameof(song));

            var byId = new Dictionary<string, int>(StringComparer.Ordinal);
            Regions = new Region[sections.Length];
            FirstStep = new int[sections.Length];
            ReturnStep = new int[sections.Length];
            Array.Fill(FirstStep, -1);
            for (int i = 0; i < sections.Length; i++)
            {
                var section = sections[i];
                long end = i + 1 < sections.Length ? sections[i + 1].Start : SourceLength;
                if (end > SourceLength || end <= section.Start || At(end) <= At(section.Start))
                    throw new ArgumentException("Each section must occupy at least one rendered frame.", nameof(song));
                if (string.IsNullOrWhiteSpace(section.Id) || !byId.TryAdd(section.Id, i))
                    throw new ArgumentException("Each section needs a unique identifier.", nameof(song));
                Regions[i] = new(section.Start, end, At(section.Start), At(end));
            }

            bool automatic = song.Arrangement.Count == 0;
            Order = new Take[automatic ? sections.Length : song.Arrangement.Count];
            for (int i = 0; i < Order.Length; i++)
            {
                int region = i, passes = 1;
                if (!automatic)
                {
                    var entry = song.Arrangement[i];
                    if (!byId.TryGetValue(entry.SectionId, out region) || entry.Repeats is < 1 or > 32)
                        throw new ArgumentException("Check the section and repeat count of each arrangement step.", nameof(song));
                    passes = entry.Repeats;
                }
                Order[i] = new(region, passes);
                if (FirstStep[region] < 0)
                    FirstStep[region] = i;
            }

            // An omitted section can be auditioned by scrubbing. At its end, resume
            // at the next included section in source order without a linear search.
            int resume = -1;
            for (int i = sections.Length - 1; i >= 0; --i)
            {
                ReturnStep[i] = resume;
                if (FirstStep[i] >= 0)
                    resume = FirstStep[i];
            }

            Bus = new MixBus(song, Audio);
        }

        public long At(long source) => (long)Math.Round(source / Tempo);

        public int RegionAt(long source)
        {
            int low = 0, high = Regions.Length - 1;
            while (low < high)
            {
                int mid = low + (high - low + 1) / 2;
                if (Regions[mid].SourceStart > source) high = mid - 1;
                else low = mid;
            }
            return low;
        }

        public void CheckUpdate(Song song)
        {
            if (song.Id != SongId || song.Frames != SourceLength || song.Tempo != Tempo ||
                song.Semitones != Semitones || song.Stems.Count != Audio.Length)
                throw new InvalidOperationException("Reload the mixer after changing the audio or song length.");
            for (int i = 0; i < Audio.Length; i++)
            {
                if (StemIds[i] != song.Stems[i].Id)
                    throw new InvalidOperationException("Reload the mixer after changing the stem order.");
            }
        }
    }

    private readonly record struct SpanLoop(long SourceStart, long SourceEnd, long Start, long End)
    {
        public bool Active => End > Start;
        public bool Contains(long source) => source >= SourceStart && source < SourceEnd;
    }

    private struct Cursor
    {
        public bool Running;
        public bool Ended;
        public long Source;
        public long Frame;
        public int Region;
        public int Step;
        public int Pass;
        public long Loops;
        public int FadeIn;
        public long CountFrame;
        public long CountEnd;
        public int CountBeats;
        public double CountPeriod;
        public int CountMeter;

        public readonly bool Counting => CountFrame < CountEnd;

        public void Place(ProgramMap map, long source, int step = -1)
        {
            Source = Math.Clamp(source, 0, map.SourceLength);
            Region = map.RegionAt(Source);
            var region = map.Regions[Region];
            Ended = Source == map.SourceLength;
            if (Ended) Running = false;
            // Two adjacent source frames can map to the same rendered frame.
            // Give that sample to the region that owns it in the rendered clock.
            // Backing up a frame here causes an extra sample on every A–B wrap.
            Frame = map.At(Source);
            if (!Ended && Frame >= region.End)
            {
                if (Region + 1 < map.Regions.Length) ++Region;
                else Frame = region.End - 1;
            }
            Step = step >= 0 && map.Order[step].Region == Region ? step : map.FirstStep[Region];
            Pass = 1;
            CountFrame = CountEnd = 0;
            FadeIn = 0;
        }

        public void Cue(ProgramMap map, SpanLoop range)
        {
            this = default;
            Place(map, range.Active ? range.SourceStart : map.Regions[map.Order[0].Region].SourceStart);
        }

        public void Advance(ProgramMap map, long count, SpanLoop range)
        {
            Frame += count;
            var region = map.Regions[Region];
            long start = region.SourceStart, end = region.SourceEnd;
            if (range.Active)
            {
                start = Math.Max(start, range.SourceStart);
                end = Math.Min(end, range.SourceEnd);
            }
            Source = Math.Clamp((long)Math.Round(Frame * map.Tempo), start, end - 1);
        }
    }
}

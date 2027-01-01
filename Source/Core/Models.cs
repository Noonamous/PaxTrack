namespace PaxTrack;

// All positions and lengths in a saved set use the original audio clock.
public static class Clock
{
    public const int Rate = 48_000;
    public static long Frames(double seconds) => (long)Math.Round(seconds * Rate);
}

public sealed class TrackSet
{
    public int Version { get; set; } = 1;
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "New set";
    public List<Song> Songs { get; set; } = new();
    public string SelectedSongId { get; set; } = "";
    public string Notes { get; set; } = "";
}

public sealed class Song
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Title { get; set; } = "Untitled";
    public double Bpm { get; set; } = 96;
    public int BeatsPerBar { get; set; } = 4;
    public string Key { get; set; } = "";
    public string Notes { get; set; } = "";
    public double Tempo { get; set; } = 1.0; // Speed ratio. 0.8 to 1.2.
    public int Semitones { get; set; } // -5 to +5
    public long Frames { get; set; } = 48_000 * 60;
    public List<Stem> Stems { get; set; } = new();
    public List<Section> Sections { get; set; } = new() { new Section() };
    // Empty plays all sections in source order, once.
    public List<Step> Arrangement { get; set; } = new();
    public bool Click { get; set; }
    public double ClickDb { get; set; } = -18;
    public int ClickOutput { get; set; } = 2; // One-based mono channel. 0 = off.
    public int CountIn { get; set; } // bars
    public double MasterDb { get; set; } = -6;
}

public sealed class Stem
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Audio";
    public string File { get; set; } = ""; // Relative to the set, managed by SetLibrary.
    public long Frames { get; set; }
    public int Channels { get; set; }
    public string Role { get; set; } = "Music"; // Music, Rhythm, Guide, Click
    public double Db { get; set; } = -6;
    public double Pan { get; set; } // -1..1
    public bool Mute { get; set; }
    public bool Solo { get; set; }
    public int Output { get; set; } = 1; // One-based first channel. 0 = off.
    public bool Stereo { get; set; } = true;
}

public sealed class Section
{
    public string Id { get; set; } = Guid.NewGuid().ToString("N");
    public string Name { get; set; } = "Start";
    public long Start { get; set; }
    public string Cue { get; set; } = "";
}

public sealed class Step
{
    public string SectionId { get; set; } = "";
    public int Repeats { get; set; } = 1; // total passes, 1..32
}

public sealed record Pcm(float[] Data, int Channels)
{
    public int Frames => Data.Length / Channels;
}

public delegate void RenderAudio(Span<float> output, int channels);
public sealed record OutputDevice(string Id, string Name, int Channels, int Rate) { public uint ChannelMask { get; init; } }

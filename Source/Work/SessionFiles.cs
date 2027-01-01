using System.IO;
using System.Text.Json;

namespace PaxTrack;

/// <summary>Each portable folder has its own data and single writer. No device or play state is serialized.</summary>
internal sealed class SessionFiles : IDisposable
{
    public string Home { get; }
    public SetLibrary Library { get; }
    public bool Interrupted { get; }
    readonly FileStream owner;
    readonly string marker;
    readonly string selection;
    bool clean;

    public SessionFiles(string home)
    {
        Home=LocalFiles.Folder(LocalFiles.LocalPath(home));
        Library=new SetLibrary(Path.Combine(Home,"Sets"));
        marker=LocalFiles.CheckNode(Path.Combine(Home,"session.active"));
        selection=LocalFiles.CheckNode(Path.Combine(Home,"last-set.txt"));
        try { owner=new FileStream(LocalFiles.CheckNode(Path.Combine(Home,"desk.lock")),FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None); }
        catch(IOException e){throw new IOException("PaxTrack could not lock this library. Close the other copy or check write access.",e);}
        Interrupted=File.Exists(marker);
        using var signal=new FileStream(marker,FileMode.Create,FileAccess.Write,FileShare.Read);
        signal.Write("PaxTrack session v1"u8);
        signal.Flush(true);
    }

    public TrackSet First(out string? warning)
    {
        warning=null;
        var choices=Library.List();
        if (choices.Count==0)return Soundcheck.Create(Library);
        string? selected=null;
        if(File.Exists(selection) && new FileInfo(selection).Length<=128)
            selected=File.ReadAllText(selection).Trim();
        var pick=choices.FirstOrDefault(c=>c.Id==selected && c.Error==null)??choices.FirstOrDefault(c=>c.Error==null);
        if(pick is null)
        {
            warning="No saved set could be opened. Import a backup from Sets. Your existing files are untouched.";
            return new TrackSet {Name="Recovery set"};
        }
        var set=Library.Open(pick.Id);
        if(selected!=null && pick.Id!=selected)warning="The last set is unavailable. Opened the most recent readable set.";
        warning=Library.LastRecovery??warning;
        return set;
    }

    public void Remember(TrackSet set)
    {
        string temp=Path.Combine(Home,$".selection-{Guid.NewGuid():N}");
        try {
            File.WriteAllText(temp,set.Id);
            File.Move(temp,selection,true);
        } finally { if (File.Exists(temp)) File.Delete(temp); }
    }

    public void Complete() => clean=true;
    public void Dispose()
    {
        try { if(clean && File.Exists(marker))File.Delete(marker); }
        finally { owner.Dispose(); }
    }
}

internal static class Soundcheck
{
    public static TrackSet Create(SetLibrary library)
    {
        var result=new TrackSet{Name="Sunday rehearsal",Notes="Soundcheck set with synthetic pulses, single-frequency test tones and click. Use New set for your own stems."};
        var check=new Song{
            Title="Channel check",Bpm=96,Frames=Clock.Frames(60),MasterDb=-12,ClickOutput=2,
            Notes="Synthetic test signals only. Music channels are on output 1. Guide and monitor checks go to output 2.",
            Sections=[
                new(){Name="Start",Cue="Check the input meters."},
                new(){Name="Levels",Start=Clock.Frames(10),Cue="Match the reference level."},
                new(){Name="Pulses",Start=Clock.Frames(25),Cue="Watch the transient peaks."},
                new(){Name="Monitors",Start=Clock.Frames(35),Cue="Confirm the guide is isolated on output 2."},
                new(){Name="Return",Start=Clock.Frames(50),Cue="Bring the monitor level down."}
            ]
        };
        string[] names=["Reference","Pulse train","Line A","Line B","Guide pulse","Monitor return"];
        for(int lane=0;lane<names.Length;lane++)
        {
            var stem=new Stem{Name=names[lane],Db=lane switch{0=>-9,1=>-11,2=>-13,3=>-13,4=>-15,_=>-15},Output=lane>=4?2:1,
                Stereo=false,Role=lane>=4?"Guide":lane==1?"Rhythm":"Music"};
            library.PutWave(result,stem,Tone(lane,(int)check.Frames));
            check.Stems.Add(stem);
        }
        var split=RunOrder.Clone(check);
        split.Id=Guid.NewGuid().ToString("N");
        split.Title="Monitor split";
        split.Notes="Output 1 carries the reference. Output 2 carries the monitor pulse.";
        split.Stems=[split.Stems[0],split.Stems[4]];
        split.Sections=[new(){Name="Reference",Cue="Check the left channel."},new(){Name="Monitor",Start=Clock.Frames(30),Cue="Check the right channel."}];
        var repeat=RunOrder.Clone(check);
        repeat.Id=Guid.NewGuid().ToString("N");
        repeat.Title="Section jumps";
        repeat.Notes="The second section repeats twice, then the arrangement skips to the final section. Select a step to queue a jump.";
        repeat.Arrangement=[new(){SectionId=repeat.Sections[0].Id},new(){SectionId=repeat.Sections[1].Id,Repeats=2},new(){SectionId=repeat.Sections[4].Id}];
        var click=new Song{
            Title="Count-in practice",Bpm=80,BeatsPerBar=3,CountIn=1,Click=true,Frames=Clock.Frames(36),MasterDb=-12,
            Notes="Click only, on output 2. Start with a one-bar count-in.",
            Sections=[new(){Name="First pass",Cue="Three beats per bar."},new(){Name="Second pass",Start=Clock.Frames(18),Cue="Watch for the last bar."}]
        };
        result.Songs=[check,split,repeat,click];
        result.SelectedSongId=check.Id;
        library.Save(result);
        return result;
    }

    // Isolated electronics checks only. A single fixed test frequency with different
    // non-melodic gate / envelope shapes is used on every lane. No songs or samples.
    static Pcm Tone(int lane,int length)
    {
        var data=new float[length];
        double[] period=[.55,.32,.76,.91,1.34,1.83];
        double[] duty=[.96,.45,.82,.69,.43,.93];
        var random=new Random(9221+lane);
        int cycle=(int)(period[lane]*Clock.Rate);
        int active=(int)(cycle*duty[lane]);
        const int hz=400;
        for(int frame=0;frame<length;frame+=cycle)
        {
            double t=frame/(double)Clock.Rate;
            double envelope=0.35+0.65*random.NextDouble();
            double ramp=0.38+.62*Math.Abs(Math.Sin(t*(lane+1)*.088+lane));
            if(lane==0 && t>=10 && t<25)ramp=1;
            if(lane==2 && (t<4||t>49))continue;
            if(lane==3 && (t<12||t>53))continue;
            if(lane==4 && t>5 && t<20)continue;
            if(lane==5 && t<18)continue;
            for(int n=0;n<active && frame+n<length;n++){
                var u=(double)n/active;
                double shape=lane switch{
                    1=>Math.Exp(-6*u),2=>Math.Sin(Math.PI*u),3=>1-u,4=>Math.Exp(-4*u),
                    5=>Math.Pow(Math.Sin(Math.PI*u),.45),_=>.72+.28*Math.Cos(Math.Tau*u)};
                double edge=Math.Min(1,Math.Min(n,active-n)/250d);
                data[frame+n]=(float)(.46*envelope*ramp*shape*edge*Math.Sin(Math.Tau*hz*(frame+n)/Clock.Rate));
            }
        }
        return new Pcm(data,1);
    }
}

internal static class RunOrder
{
    public static T Clone<T>(T value)=>JsonSerializer.Deserialize<T>(JsonSerializer.SerializeToUtf8Bytes(value))!;
    public static List<Step> Steps(Song song) => song.Arrangement.Count>0 ? song.Arrangement :
        song.Sections.Select(s=>new Step{SectionId=s.Id}).ToList();
    public static void Materialize(Song song) { if(song.Arrangement.Count==0)song.Arrangement=Steps(song); }
    // Markers are ordered in source frames. This lookup also runs on every
    // painted marker in the Timeline, so avoid scanning the list and capturing
    // a predicate for each of up to 512 visible section labels per frame.
    static int After(Song song,long frame)
    {
        int lo=0,hi=song.Sections.Count;
        while(lo<hi){
            int mid=lo+(hi-lo)/2;
            if(song.Sections[mid].Start<=frame)lo=mid+1;
            else hi=mid;
        }
        return lo;
    }
    public static Section At(Song song,long frame) => song.Sections[Math.Max(0,After(song,frame)-1)];
    public static long End(Song song,Section section){
        int next=After(song,section.Start);
        return next<song.Sections.Count?song.Sections[next].Start:song.Frames;
    }
    public static long Duration(Song song)
    {
        if(song.Arrangement.Count==0)return song.Frames;
        long frames=0;
        foreach (var step in song.Arrangement)
        {
            var section=song.Sections.First(s=>s.Id==step.SectionId);
            frames+=step.Repeats*(End(song,section)-section.Start);
        }
        return frames;
    }
    public static string Route(Stem stem)=>stem.Output==0?"Off":stem.Stereo?$"{stem.Output}–{stem.Output+1}":stem.Output.ToString();
    public static string? OutputProblem(Song song,int channels)
    {
        if(song.Stems.Any(s=>s.Output>0 && (s.Stereo?s.Output+1:s.Output)>channels))
            return $"A stem in “{song.Title}” needs more than {channels} channels.";
        if((song.Click||song.CountIn>0) && (song.ClickOutput<1||song.ClickOutput>channels))
            return $"Choose a valid click channel for “{song.Title}”.";
        return null;
    }
    public static bool SharesGuide(Song song,bool includeClick=false)
    {
        var house=new HashSet<int>();
        var guides=new HashSet<int>();
        if(song.Click||song.CountIn>0||includeClick) guides.Add(song.ClickOutput);
        foreach(var stem in song.Stems.Where(s=>s.Output!=0))
        {
            var target=stem.Role is "Click" or "Guide"?guides:house;
            target.Add(stem.Output);
            if(stem.Stereo)target.Add(stem.Output+1);
        }
        return guides.Overlaps(house);
    }
}

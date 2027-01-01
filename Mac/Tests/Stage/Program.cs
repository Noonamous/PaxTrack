// Derived from Tests/Stage/Program.cs. Windows access lists, UNC paths and
// share-mode locks are replaced by their macOS equivalents. The rest is unchanged.
using System.Diagnostics;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using ExampleReceiver;
using PaxTrack;

static class StageChecks
{
    static readonly string Root = Path.GetFullPath(Path.Combine(Environment.CurrentDirectory,"Mac","Tests","Stage","Temp"));
    static readonly string Evidence = Path.GetFullPath(Path.Combine(Environment.CurrentDirectory,"Mac","Evidence"));
    static readonly List<string> homes = new();
    static int checks;
    static int groups;

    static void Check(bool result, string description)
    {
        ++checks;
        if (!result) throw new Exception("Failed: " + description);
    }

    static void Expect<T>(Action action, string description) where T : Exception
    {
        try { action(); }
        catch (T) { Check(true, description); return; }
        throw new Exception($"Expected {typeof(T).Name}: {description}");
    }

    static void Group(string result)
    {
        ++groups;
        Console.WriteLine($"PASS  {result}");
    }

    static string NewHome()
    {
        var name = Guid.NewGuid().ToString("N");
        var home = Directory.CreateDirectory(Path.Combine(Root, name)).FullName;
        homes.Add(home);
        return home;
    }

    static Song Fixture()
    {
        var sample = new Song
        {
            Title="Line check", Key="PRIVATE-KEY", Notes="DO-NOT-EXPORT NOTES", Click=true, CountIn=1,
            Frames=4 * Clock.Rate, Bpm=120, BeatsPerBar=4,
            Stems=[new() {Name="PRIVATE-STEM", File="drive/hidden-source.wav", Frames=4 * Clock.Rate, Channels=1}],
            Sections=[
                new() {Name="Start", Cue="Hold."},
                new() {Name="Bypass", Start=Clock.Rate, Cue="Check the monitor."},
                new() {Name="Return", Start=2*Clock.Rate,Cue="Check façade.\nReady <go> & 🎚"},
                new() {Name="Tail", Start=3*Clock.Rate, Cue="DO-NOT-EXPORT OTHER CUE"}
            ]
        };
        sample.Arrangement=[
            new() {SectionId=sample.Sections[2].Id, Repeats=2},
            new() {SectionId=sample.Sections[0].Id},
            new() {SectionId=sample.Sections[3].Id}
        ];
        return sample;
    }

    static Mixer Load(Song song)
    {
        var mixer=new Mixer();
        mixer.Load(song,[new Pcm(new float[4*Clock.Rate],1)]);
        return mixer;
    }

    static void Pull(Mixer mixer, int frames)
    {
        // Never connected to a system endpoint. Only zeros plus the mixer metronome.
        var output=new float[2048];
        for (int left=frames;left>0;left-=1024)
            mixer.Render(output.AsSpan(0,Math.Min(left,1024)*2),2);
    }

    static async Task WaitFor(Func<bool> condition,string description)
    {
        var clock=Stopwatch.StartNew();
        while(!condition())
        {
            if(clock.ElapsedMilliseconds>5000)throw new TimeoutException(description);
            await Task.Delay(10);
        }
    }

    static async Task<StageDisplay> WaitForStatus(StageFeed feed, string state)
    {
        var reader = new ReadOnlyStage();
        StageDisplay? d = null;
        await WaitFor(()=> {
            if(feed.Error!=null)throw new Exception(feed.Error);
            d=reader.Poll(feed.FilePath);
            return d?.Transport==state;
        }, $"No status for {state}");
        return d!;
    }

    static byte[] ReadBytes(string path)
    {
        using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
        var bytes=new byte[input.Length];input.ReadExactly(bytes);return bytes;
    }

    static void Navigation()
    {
        var song=Fixture();
        var mixer=Load(song);
        StageSignal Read()=>mixer.StageStatus(song,false);
        Check(Read() is {Transport:"stationary",Section:"Return",Pass:1,Passes:2,Step:1,
            NextSection:"Return",NextReason:"repeat",Beat:1}, "cue programmed section");
        mixer.Play(true);
        Check(Read() is {Transport:"countIn",CountRemaining:4,Beat:1,SourceFrame:96000},"start count-in");
        Pull(mixer,Clock.Rate/2);
        Check(Read() is {Transport:"countIn",CountRemaining:3,Beat:2,SourceFrame:96000},"count-in frame freeze");
        Pull(mixer,Clock.Rate+Clock.Rate/2);
        Check(Read() is {Transport:"playing",CountRemaining:0,Beat:1,SourceFrame:96000},"count release");
        Pull(mixer,Clock.Rate);
        Check(Read() is {Section:"Return",Pass:2,NextSection:"Start",NextReason:"order",Wraps:1},"programmed repeat");
        mixer.Loop=true;
        Check(Read() is {NextSection:"Return",NextReason:"hold",SectionLoop:true},"section hold");
        mixer.Queue(2);
        Check(Read() is {NextSection:"Tail",NextReason:"queue",QueuedStep:3},"queue overrides hold");
        Pull(mixer,Clock.Rate);
        Check(Read() is {Section:"Tail",Step:3,QueuedStep:null,NextReason:"hold"},"queue consumed once");
        mixer.Loop=false;
        Pull(mixer,Clock.Rate);
        Check(Read() is {Transport:"ended",NextSection:null,NextReason:"none",SourceFrame:192000},"natural stop");
        mixer.Seek(Clock.Rate+1);
        Check(Read() is {Section:"Bypass",Step:null,NextSection:"Return",NextReason:"return"},"omitted source section");
        mixer.SetRange(Clock.Rate/2,Clock.Rate*2);
        mixer.Seek(Clock.Rate/2);mixer.Loop=true;
        Check(Read() is {Section:"Start",NextSection:"Bypass",NextReason:"source",RangeStartFrame:24000,
            RangeEndFrame:96000,SectionLoop:false},"range suppresses section hold");
        mixer.Play();Pull(mixer,Clock.Rate/2);
        Check(Read() is {Section:"Bypass", NextSection:"Start",NextReason:"range"},"range wrap preview");
        Pull(mixer,Clock.Rate);
        Check(Read() is {Section:"Start", SourceFrame:24000},"range wrapped");
        mixer.Pause();
        Check(Read() is {Transport:"stationary",SourceFrame:24000},"paused");
        mixer.ClearRange();mixer.Stop();
        Check(Read() is {Section:"Return",Pass:1,Step:1,NextReason:"hold"},"stop returns to program beginning");
        song.Arrangement.RemoveAt(2);mixer.Load(song,[new Pcm([],1)]);
        mixer.Jump(1);mixer.Play();Pull(mixer,Clock.Rate);
        Check(Read() is {Transport:"ended",Section:"Start",NextSection:null,SourceFrame:48000},"ended at a middle marker");
        Group("16 stage transport and arrangement transitions from the actual mixer cursor");
    }

    static void BoundaryParity()
    {
        var rng = new Random(733);
        var song = Fixture();
        song.Click=false;
        song.Frames=4000;
        for(int i=0;i<4;i++)song.Sections[i].Start=i*1000;
        int count=0;
        foreach(double tempo in new[]{.8,.95,1,1.08,1.2})
        {
            song.Tempo=tempo;
            var mixer=Load(song);
            for(int i=0;i<150;i++)
            {
                int start=rng.Next(0,3900);
                int end=(start/1000+1)*1000;
                mixer.ClearRange();mixer.Seek(start);
                mixer.Loop=rng.Next(2)==1;
                if(rng.Next(3)==1)
                {
                    int b=rng.Next(start+12,4001);
                    mixer.SetRange(Math.Max(start-200,0),b);
                    end=Math.Min(end,b);
                }
                else if(rng.Next(3)==1)mixer.Queue(rng.Next(3));
                var before=mixer.StageStatus(song,false);
                int delta=(int)(Math.Round(end/tempo)-Math.Round(start/tempo));
                if(delta<=0)continue;
                mixer.Play();Pull(mixer,delta);
                var after=mixer.StageStatus(song,false);
                Check(before.NextSection == (mixer.Ended?null:after.Section),
                    $"predicted boundary mismatch at {start} × {tempo}, {before.NextReason} {before.NextSection} -> {after.Section}");
                count++;
            }
        }
        Group($"{count} predictions equal the next rendered section at five rates, including A–B wraps and queues");
    }

    static void Validate()
    {
        var now=DateTimeOffset.Parse("2026-01-01T12:00:00.500Z");
        var example=File.ReadAllBytes(Path.Combine("Docs","stage-example.json"));
        Check(new ReadOnlyStage().Accept(example,now) is {Song:"Channel check",Section:"Levels",Beat:1},"example accepted");
        Check(new ReadOnlyStage().Accept(example,now.AddSeconds(1.500))==null,"expiry exclusive");
        Check(new ReadOnlyStage().Accept(example,now.AddSeconds(-1))==null,"future rejected");
        var original=Encoding.UTF8.GetString(example);
        void Reject(string text) => Check(new ReadOnlyStage().Accept(Encoding.UTF8.GetBytes(text),now)==null,"reject bad JSON or contract");
        Reject("{}");Reject("{");Reject("null");Reject("[]");Reject(original[..12]);Reject(new string(' ',65537));
        Reject(original.Replace("\"version\": 1","\"version\": 2"));
        Reject(original.Replace("\"version\": 1","\"version\": 1, \"version\": 1"));
        Reject(original.Replace("\"version\": 1","\"version\": 1, \"command\":\"go\""));
        Reject(original.Replace("\"display\": {","\"display\": { \"privateNote\": \"no\","));
        Reject(original.Replace("\"armed\": false","\"armed\": null"));
        Reject(original.Replace("\"countRemaining\": 0","\"countRemaining\": 2"));
        Reject(original.Replace("\"beat\": 1","\"beat\": 5"));
        Reject(original.Replace("\"step\": 2","\"step\": 0"));
        Reject(original.Replace("\"sourceFrame\": 600000","\"sourceFrame\": 3000000"));
        Reject(original.Replace("\"rangeStartFrame\": null","\"rangeStartFrame\": 600"));
        Reject(original.Replace("\"pass\": 1","\"pass\": 3"));
        Reject(original.Replace("\"song\": \"Channel check\"","\"song\": null"));
        Reject(original.Replace("\"nextSection\": \"Pulses\"","\"nextSection\": null"));
        Reject(original.Replace("12:00:02.000Z","12:00:04.000Z"));
        Reject(original.Replace("12:00:00.000Z","no-time"));
        Reject(original.Replace("\"playing\"","\"loading\""));
        Reject(original.Replace("\"cue\": \"Match the reference level.\"","\"cue\": null"));
        Reject(original.Replace("\"version\": 1,",""));
        Reject(original.Replace("\"paxtrack.stage\"","\"unrecognized.protocol\""));
        Reject(original.Replace("\"observedAt\":","\"observedAt_\":"));
        Reject(original.Replace("\"display\": {","\"display\": null, \"alternate\": {"));
        Reject(original.Replace("\"Channel check\"","\"\\u0000\""));
        Reject(original.Replace("\"Channel check\"","\"\\uD800\""));
        Reject(original.Replace("\"sequence\": 18","\"sequence\": 0"));
        Check(new ReadOnlyStage().Accept([255,255,255,0],now)==null,"reject malformed UTF-8");
        var tracker=new ReadOnlyStage();
        Check(tracker.Accept(example,now)!=null && tracker.Accept(example,now)!=null,"same frame can be re-read");
        Check(tracker.Accept(Encoding.UTF8.GetBytes(original.Replace("Channel check","Swapped")),now)==null,"mutated replay");
        Check(tracker.Accept(Encoding.UTF8.GetBytes(original.Replace("\"sequence\": 18","\"sequence\": 17")),now)==null,"sequence rollback");
        Group("Strict receiver recognizes version 1 and rejects stale, malformed, repeated or unexpected fields");
    }

    static async Task Feed()
    {
        var home=NewHome();
        var song=Fixture();
        var mixer=Load(song);
        using var feed=new StageFeed(home);
        feed.Tick(song,mixer,false);feed.Disable();
        Check(!feed.Enabled && !Directory.EnumerateFileSystemEntries(home).Any(),"inert before permission");
        feed.Enable();feed.Enable();
        Check(feed.Enabled&&!File.Exists(feed.FilePath),"enable waits for valid tick");
        using var rival=new StageFeed(home);
        Expect<IOException>(rival.Enable,"second publisher denied");
        Check(!rival.Enabled && rival.Error!=null,"rival failed closed");
        feed.Tick(song,mixer,false);
        var read=await WaitForStatus(feed,"stationary");
        Check(read is {Armed:false, Step:1,NextReason:"repeat"}&&read.Cue==song.Sections[2].Cue,"UTF-8 round-trip");
        string file=feed.FilePath;
        var data=ReadBytes(file);
        File.WriteAllBytes(Path.Combine(Evidence,"stage-observed-v1.json"),data);
        Check(data[0]=='{',"no BOM");
        string text=Encoding.UTF8.GetString(data);
        foreach(string forbidden in new[]{"PRIVATE", "DO-NOT-EXPORT", "hidden-source",song.Id,song.Stems[0].Id,
            song.Sections[2].Id, "Notes", "Audio/", home,".wav","device","token","command"})
            Check(!text.Contains(forbidden,StringComparison.OrdinalIgnoreCase),$"filtered {forbidden}");
        if(OperatingSystem.IsMacOS())
        {
            Check(File.GetUnixFileMode(file)==(UnixFileMode.UserRead|UnixFileMode.UserWrite),"file is private to this user");
            Check(File.GetUnixFileMode(Path.GetDirectoryName(file)!)==(UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute),"folder is private to this user");
        }
        var clock=Stopwatch.StartNew();
        for(int i=0;i<100_000;i++)feed.Tick(song,mixer,false);
        clock.Stop();
        Console.WriteLine($"  100,000 rapid control-thread Tick calls took {clock.Elapsed.TotalMilliseconds:F3} ms");
        Check(ReadBytes(file).SequenceEqual(data),"rate limited identical ticks");
        await Task.Delay(1040);
        feed.Tick(song,mixer,false);
        await WaitFor(()=>!ReadBytes(file).SequenceEqual(data),"stationary heartbeat");
        var beat=ReadBytes(file);
        using(var envelope=JsonDocument.Parse(beat))Check(envelope.RootElement.GetProperty("sequence").GetInt64()==2,"one stationary heartbeat");
        await Task.Delay(160);mixer.Play(true);feed.Tick(song,mixer,false);
        Check((await WaitForStatus(feed,"countIn")).CountRemaining==4,"count-in on wire");
        await Task.Delay(160);Pull(mixer,2*Clock.Rate);feed.Tick(song,mixer,true);
        Check((await WaitForStatus(feed,"playing")).Armed,"only simulated armed flag, no device");
        feed.Disable();
        Check(!feed.Enabled && feed.Error==null && !File.Exists(file),"disable revokes file");
        Check(!Directory.EnumerateFileSystemEntries(Path.GetDirectoryName(file)!).Any(),"no pending files");
        feed.Tick(song,mixer,false);
        Check(!File.Exists(file),"disabled writer remains off");
        feed.Enable();feed.Tick(song,mixer,false);await WaitForStatus(feed,"playing");
        using(var prev=JsonDocument.Parse(data))
        using(var next=JsonDocument.Parse(ReadBytes(file)))
            Check(prev.RootElement.GetProperty("session").GetString()!=next.RootElement.GetProperty("session").GetString(),
                "fresh random session");
        feed.Dispose();feed.Dispose();
        Check(!File.Exists(file),"dispose revokes");
        Expect<ObjectDisposedException>(feed.Enable,"disposed feed cannot restart");
        Check(mixer.Playing && mixer.Position==2*Clock.Rate,"no transport control by stage");
        Group("Opt-in, 1 Hz idle heartbeat, private file mode on macOS, narrow data projection, revocation and session reset");
    }

    static async Task Stress()
    {
        var song=Fixture();song.Click=false;
        var mixer=Load(song);
        var home=NewHome();
        using var feed=new StageFeed(home);
        feed.Enable();mixer.Play();mixer.Loop=true;
        feed.Tick(song,mixer,false);await WaitForStatus(feed,"playing");
        using var sample = JsonDocument.Parse(ReadBytes(feed.FilePath));
        long first=sample.RootElement.GetProperty("sequence").GetInt64();
        using var cancel=new CancellationTokenSource();
        long valid=0,empty=0;
        var reader=Task.Run(()=>{
            var receiver=new ReadOnlyStage();
            while(!cancel.IsCancellationRequested)
            {
                if(receiver.Poll(feed.FilePath)==null)++empty;
                else ++valid;
                Thread.Sleep(1);
            }
        });
        var wall=Stopwatch.StartNew();
        double maxUs=0;
        int pulls=0;
        while(wall.Elapsed.TotalMilliseconds<2400)
        {
            Pull(mixer,960);
            long stamp=Stopwatch.GetTimestamp();
            feed.Tick(song,mixer,false);
            maxUs=Math.Max(maxUs,Stopwatch.GetElapsedTime(stamp).TotalMicroseconds);
            ++pulls;
            await Task.Delay(12);
        }
        wall.Stop();cancel.Cancel();await reader;
        Check(feed.Enabled && feed.Error==null, "reader did not block rename");
        using var last=JsonDocument.Parse(ReadBytes(feed.FilePath));
        long count=last.RootElement.GetProperty("sequence").GetInt64()-first;
        Console.WriteLine($"  {valid} valid reads, {empty} misses, {count} replacements in {wall.Elapsed.TotalSeconds:F3}s, {pulls} polls, max Tick {maxUs:F1} us");
        Check(valid>20 && empty==0,"no empty or torn observations during concurrent use");
        Check(count>=4 && count<=Math.Ceiling(wall.Elapsed.TotalSeconds*8),"bounded update rate");
        feed.Disable();
        Check(!File.Exists(feed.FilePath),"no stale file after concurrent polling");
        for(int n=0;n<12;n++)
        {
            feed.Enable(); feed.Tick(song,mixer,false);feed.Disable();
            Check(!File.Exists(feed.FilePath)&&feed.Error==null,"cancel first frame without reopening");
        }
        Group("Bounded producer, continuous read-with-delete-sharing, cancellation during first publish");
    }

    static async Task Failure()
    {
        Expect<ArgumentException>(()=>new StageFeed("relative"),"no cwd resolution");
        Policy();
        var home=NewHome();
        var mixer=Load(Fixture());
        using var feed=new StageFeed(home);
        feed.Enable();
        feed.Tick(Fixture(),mixer,false);
        Check(!feed.Enabled && feed.Error!=null,"mismatched model and engine fail closed");
        feed.Disable();
        File.WriteAllText(feed.FilePath,"unrelated test file");
        Expect<IOException>(feed.Enable,"unrelated file refused");
        Check(File.ReadAllText(feed.FilePath)=="unrelated test file","unrelated file remains");
        File.Delete(feed.FilePath); // The intentionally unrelated fixture, just verified unchanged.
        // POSIX renames succeed under an open reader, so replace the file instead.
        var s=Fixture();mixer=Load(s);mixer.Play();
        using var blocked=new StageFeed(NewHome());
        blocked.Enable();
        blocked.Tick(s,mixer,false);
        await WaitForStatus(blocked,"playing");
        await Task.Delay(160);Pull(mixer,1024);
        File.WriteAllText(blocked.FilePath,"unrelated replacement");
        blocked.Tick(s,mixer,false);
        await WaitFor(()=>!blocked.Enabled,"I/O error disables sharing");
        blocked.Disable();
        Check(blocked.Error!=null && mixer.Playing,"output error does not affect transport");
        Check(File.ReadAllText(blocked.FilePath)=="unrelated replacement","replacement untouched");
        File.Delete(blocked.FilePath);
        blocked.Enable();
        blocked.Tick(s,mixer,false);
        await WaitForStatus(blocked,"playing");blocked.Disable();
        Check(!File.Exists(blocked.FilePath),"operator re-enable after the file is removed");
        Group("Unsafe paths, competing publisher, unrelated and replaced files, model mismatch and manual recovery");
    }

    static void Policy()
    {
        void Deny<T>(string reason,Action<FakeDisk> change) where T:Exception
        {
            string home=NewHome();
            string stage=Path.Combine(home,"Stage");
            Directory.CreateDirectory(stage);
            var disk=new FakeDisk();
            change(disk);
            Expect<T>(()=>new StageFiles(Path.Combine(stage,"status-v1.json"),disk),reason);
            Check(!Directory.EnumerateFileSystemEntries(stage).Any(),"existing folder untouched");
        }
        Deny<UnauthorizedAccessException>("group or public access",d=>d.Mode=0x1e8);
        Deny<UnauthorizedAccessException>("read-only folder",d=>d.Mode=0x140);
        Deny<UnauthorizedAccessException>("another owner",d=>d.Owner=502);
        Deny<UnauthorizedAccessException>("extended access list",d=>d.List=true);
        Deny<IOException>("linked folder",d=>d.Kind=NodeKind.Link);
        Deny<IOException>("iCloud placeholder",d=>d.Offline=true);
        Deny<IOException>("network volume",d=>d.Local=false);
        Deny<IOException>("volume without ownership",d=>d.Ownership=false);
        Deny<IOException>("FAT volume",d=>d.Format="msdos");
        Deny<IOException>("ExFAT volume",d=>d.Format="exfat");
        string good=NewHome();
        Directory.CreateDirectory(Path.Combine(good,"Stage"));
        using(new StageFiles(Path.Combine(good,"Stage","status-v1.json"),new FakeDisk{Format="hfs"}))
            Check(File.Exists(Path.Combine(good,"Stage","publisher-v1.lock")),"private folder accepted");
        // A crash can leave the lock's name behind on macOS. It must not block a session.
        File.WriteAllText(Path.Combine(good,"Stage","publisher-v1.lock"),"");
        using(new StageFiles(Path.Combine(good,"Stage","status-v1.json"),new FakeDisk()))Check(true,"stale lock name");
        Group("Private folder mode, owner, access list, volume and link rules on a simulated disk");
    }

    sealed class FakeDisk:IDisk
    {
        public int Mode=0x1c0;public uint Owner=501;public bool List,Offline,Local=true,Ownership=true;
        public string Format="apfs";public NodeKind Kind=NodeKind.Folder;
        public uint User=>501;
        public bool AccessList(string path)=>List;
        public Node? Look(string path)=>path.EndsWith("Stage")?new(Kind,Offline,Mode,Owner):
            File.Exists(path)?new(NodeKind.File,false,0x180,Owner):null;
        public (bool,bool,string) Volume(string path)=>(Local,Ownership,Format);
    }

    static async Task Crash()
    {
        var home=NewHome();
        var start=new ProcessStartInfo{
            FileName=Environment.ProcessPath!,UseShellExecute=false,CreateNoWindow=true,
            WorkingDirectory=Environment.CurrentDirectory
        };
        if(Path.GetFileNameWithoutExtension(start.FileName).Equals("dotnet",StringComparison.OrdinalIgnoreCase))
            start.ArgumentList.Add(Assembly.GetExecutingAssembly().Location);
        start.ArgumentList.Add("--crash-fixture");
        start.ArgumentList.Add(Path.GetFileName(home));
        using var process=Process.Start(start)!;
        await process.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(12));
        Check(process.ExitCode==63,"abrupt fixture exit");
        using var feed=new StageFeed(home);
        Check(!feed.Enabled&&File.Exists(feed.FilePath),"new run does not silently acquire the previous permission");
        var before=ReadBytes(feed.FilePath);
        await Task.Delay(2100);
        Check(new ReadOnlyStage().Poll(feed.FilePath)==null,"real timeout after writer loss");
        var song=Fixture();
        feed.Enable();feed.Tick(song,Load(song),false);
        await WaitForStatus(feed,"stationary");
        Check(!ReadBytes(feed.FilePath).SequenceEqual(before),"reconnect only with new permission");
        feed.Disable();
        Check(!File.Exists(feed.FilePath),"clean revoke after interrupted session");
        Group("Abrupt child exit, 2s TTL, no auto-enable on restart, explicit session replacement");
    }

    static async Task<int> Main(string[] args)
    {
        try
        {
            if(!File.Exists(Path.Combine("Source","Stage","StageFeed.cs")) || !Directory.Exists(Evidence))
                throw new IOException("Run from the repository root with Tools/Environment.ps1.");
            if(args is ["--crash-fixture",var id] && Guid.TryParseExact(id,"N",out _))
            {
                var feed=new StageFeed(Path.Combine(Root,id));
                var song=Fixture();var mixer=Load(song);
                feed.Enable();mixer.Play();feed.Tick(song,mixer,false);
                await WaitForStatus(feed,"playing");
                Environment.Exit(63); // Deliberately exit the isolated test child without running Dispose.
            }
            if(args.Length>0)return 64;
            Console.WriteLine($"PaxTrack Stage v1   {DateTime.UtcNow:O}");
            Console.WriteLine($"Framework {Environment.Version}. Local file tests only. No audio or network devices opened.");
            Navigation();BoundaryParity();Validate();
            await Feed();await Stress();await Failure();await Crash();
            foreach(string home in homes)
            {
                if(Path.GetDirectoryName(home)!=Root || !Guid.TryParseExact(Path.GetFileName(home),"N",out _))
                    throw new IOException("Unexpected test fixture location.");
                var stage=Path.Combine(home,"Stage");
                if(Directory.Exists(stage))Directory.Delete(stage,false);
                Directory.Delete(home,false);
            }
            Console.WriteLine($"PASS  {checks} assertions in {groups} groups.");
            return 0;
        }
        catch(Exception ex)
        {
            Console.Error.WriteLine(ex);
            return 1;
        }
    }
}

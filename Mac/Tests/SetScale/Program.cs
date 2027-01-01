using System.Buffers.Binary;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;
using PaxTrack;

internal static class Program
{
    const int Items = 6, Lanes = 24, Buses = Lanes + 1;
    const int Block = Clock.Rate / 100;
    const double Tone = 400.137;
    static readonly Stopwatch Time = Stopwatch.StartNew();
    static void Log(string value) => Console.WriteLine($"{Time.Elapsed.TotalSeconds,9:F3} s   {value}");

    static void Need(bool ok,string message)
    {
        if(!ok) throw new InvalidOperationException(message);
    }

    static int Main(string[] args)
    {
        if(args.Length != 2 || args[1] is not ("Quick" or "Large"))return 64;
        string parent=Path.GetFullPath(args[0]);
        if(!parent.EndsWith(Path.Combine("Build","Mac","SetScale"),StringComparison.OrdinalIgnoreCase))return 65;
        var drive = new DriveInfo(Path.GetPathRoot(parent)!);
        bool large=args[1]=="Large";
        int seconds = large ? 240 : 4;
        Need(drive.AvailableFreeSpace > (large?40L:1L)<<30,"Insufficient temporary space for the scale test.");
        string scratch=Path.Combine(parent,"Synthetic-"+Guid.NewGuid().ToString("N"));
        Need(!Directory.Exists(scratch),"Scratch folder already exists.");
        Directory.CreateDirectory(scratch);
        Log($"{DateTime.UtcNow:O}   {args[1]}   runtime {Environment.Version}   player {typeof(Mixer).Assembly.GetName().Version}");
        Log($"{Items} items, {seconds} s each, {Lanes} separate mono stems each, one fixed {Tone} Hz tone at different amplitudes and a metronome.");
        Log("Unpaced in-memory mixer. No UI, driver, device or external input. Working data is temporary.");
        var owned = new Dictionary<string,string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            var library = new SetLibrary(Path.Combine(scratch,"Sets"));
            var set=new TrackSet {Name="File capacity",Notes="Test signal only"};
            int frames=seconds*Clock.Rate;
            var reference=new float[frames];
            for(int k=0;k<frames;k++)reference[k]=(float)Math.Sin((2*Math.PI*Tone/Clock.Rate)*k);
            var pcm = new Pcm(new float[frames],1);
            for(int ordinal=0;ordinal<Items;ordinal++)
            {
                var song = new Song { Title="Patch "+(ordinal+1), Frames=frames, Click=true,ClickOutput=Buses, MasterDb=0 };
                song.Sections.Clear();
                for(int section=0;section<4;section++){
                    var marker=new Section { Name="Block "+(section+1), Start=section*frames/4, Cue="Monitor check "+(section+1) };
                    song.Sections.Add(marker);
                    song.Arrangement.Add(new Step{SectionId=marker.Id,Repeats=section==1?2:1});
                }
                for(int lane=0;lane<Lanes;lane++)
                {
                    float scale=Amplitude(ordinal,lane);
                    for(int k=0;k<frames;k++)pcm.Data[k]=reference[k]*scale;
                    var stem = new Stem { Name="Input "+(lane+1), Role=lane==Lanes-1?"Guide":"Music", Output=lane+1, Stereo=false, Db=0 };
                    library.PutWave(set,stem,pcm);
                    owned.Add(Path.Combine(library.Root,set.Id,stem.File),Path.GetFileNameWithoutExtension(stem.File));
                    song.Stems.Add(stem);
                }
                set.Songs.Add(song);
                set.SelectedSongId=set.Songs[0].Id;
                library.Save(set);
                Log($"Saved item {ordinal+1} with {song.Stems.Count} distinct files");
                Need(drive.AvailableFreeSpace > (large?26L<<30:256L<<20),"Insufficient headroom for the remaining test.");
            }
            var original=library.Open(set.Id);
            long fileBytes=Items*Lanes*(frames*4L+58);
            Inspect(library,original,fileBytes);
            string archive=Path.Combine(scratch,"Patch test.paxtrack");
            library.Export(original,archive);
            long size=new FileInfo(archive).Length;
            owned.Add(archive,Digest(archive));
            bool zip64=HasZip64(archive);
            using(var zip=ZipFile.OpenRead(archive)){
                Need(zip.Entries.Count==Items*Lanes+1,"Incorrect backup item count");
                Log($"Exported {zip.Entries.Count} entries   {size} bytes   ZIP64 directory {zip64}   SHA-256 {owned[archive]}");
            }
            if(large)Need(size>uint.MaxValue && zip64,"Large run did not cross the ZIP64 threshold.");
            var imported=library.Import(archive);
            Need(imported.Id!=original.Id && library.List().Count==2,"Import was not independent.");
            var restored=library.Open(imported.Id);
            foreach(var stem in restored.Songs.SelectMany(s=>s.Stems))
                owned.Add(Path.Combine(library.Root,restored.Id,stem.File),Path.GetFileNameWithoutExtension(stem.File));
            string id=restored.Id;
            restored.Id=original.Id;
            Need(JsonSerializer.Serialize(original)==JsonSerializer.Serialize(restored),"An imported property changed.");
            restored.Id=id;
            Log("PASS   Backup restored under a fresh set ID. All other metadata identical.");
            Inspect(library,restored,fileBytes);
            long probes=0,framesPlayed=0;
            for(int i=0;i<Items;i++)
                VerifyArrangement(i,restored,library,reference,ref probes,ref framesPlayed);
            Log($"PASS   {framesPlayed} frames   {probes} exact sample probes   {Items} explicit stops at end   metronome on independent output {Buses}");
        }
        finally
        {
            // Only generated blobs that still hash to the values we wrote may be
            // released. No recursive deletion, wildcard matching, or user sets.
            int released=0;
            foreach(var entry in owned){
                string path=Path.GetFullPath(entry.Key);
                if(!path.StartsWith(scratch+Path.DirectorySeparatorChar,StringComparison.OrdinalIgnoreCase))continue;
                if(!File.Exists(path) || File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))continue;
                bool clear=true;
                for(var dir=Directory.GetParent(path);dir!=null;dir=dir.Parent){
                    if(dir.Attributes.HasFlag(FileAttributes.ReparsePoint)){clear=false;break;}
                }
                if(clear && Digest(path).Equals(entry.Value,StringComparison.OrdinalIgnoreCase)){
                    File.Delete(path);
                    released++;
                }
            }
            Log($"Released {released} of {owned.Count} hash-matched, temporary audio or archive files from the isolated scale test.");
            Need(released==owned.Count,"One or more test files changed. Preserved for review.");
        }
        Log("VERIFIED");
        return 0;
    }

    static float Amplitude(int item,int channel)=>.025f+(item*Lanes+channel)*.00025f;
    static string Digest(string path){
        using var stream=File.OpenRead(path);
        return Convert.ToHexString(SHA256.HashData(stream));
    }
    static bool HasZip64(string path){
        using var file=File.OpenRead(path);
        file.Seek(-42,SeekOrigin.End);
        Span<byte> locator=stackalloc byte[20];
        file.ReadExactly(locator);
        return BinaryPrimitives.ReadUInt32LittleEndian(locator)==0x07064b50;
    }
    static void Inspect(SetLibrary library,TrackSet set,long size){
        var elapsed=Stopwatch.StartNew();
        long before=GC.GetAllocatedBytesForCurrentThread();
        var check=ShowCheck.Inspect(set,library,Buses,CancellationToken.None);
        long allocated=GC.GetAllocatedBytesForCurrentThread()-before;
        Need(check.Errors.Count==0 && !check.SharedGuide && check.UniqueFiles==Items*Lanes && check.AudioBytes==size,
            "Unexpected preflight failure. "+string.Join(" ",check.Errors));
        Log($"PASS   Preflight verified {check.UniqueFiles} files, {size} bytes in {elapsed.Elapsed.TotalSeconds:F3} s. Managed allocations on scan thread {allocated} B. Shared guide {check.SharedGuide}.");
    }
    static void VerifyArrangement(int item,TrackSet set,SetLibrary lib,float[] reference,ref long probes,ref long total){
        var song=set.Songs[item];
        var mixer=new Mixer();
        var audio=song.Stems.Select(s=>lib.Decode(set,s)).ToArray();
        mixer.Load(song,audio);
        mixer.Play();
        var packet=new float[Block*Buses];
        int length=reference.Length/4;
        bool click=false;
        foreach(int region in new[]{0,1,1,2,3}){
            for(int pos=0;pos<length;pos+=Block){
                mixer.Render(packet,Buses);
                int mid=Block/2;
                for(int lane=0;lane<Lanes;lane++){
                    float expected=reference[region*length+pos+mid]*Amplitude(item,lane);
                    if(packet[mid*Buses+lane]!=expected)throw new InvalidDataException($"Misalignment in item {item}, region {region}, offset {pos+mid}, channel {lane+1}. Expected {expected}, got {packet[mid*Buses+lane]}.");
                    probes++;
                }
                for(int k=Lanes;!click && k<packet.Length;k+=Buses)click=packet[k]!=0;
            }
        }
        Need(mixer.Ended && !mixer.Playing && mixer.LoopCount==1 && mixer.RenderedFrames==5L*length && mixer.Clipped==0 && mixer.InvalidBuffers==0 && click,"Incorrect final state.");
        total+=mixer.RenderedFrames;
        Log($"PASS   Item {item+1}   {mixer.RenderedFrames} frames   1 repeated region   0 clips   unpaced callback over-budget count {mixer.Overruns}");
    }
}

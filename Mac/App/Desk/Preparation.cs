using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;

namespace PaxTrack;

// An optional, session-only bank of immutable PCM. Loading a different set or
// changing a source, duration, role-dependent pitch or speed invalidates the bank.
// The full media check on arm still reads the canonical asset bytes.
internal sealed partial class Desk
{
    readonly record struct RenderKey(string File,int Channels,long Frames,int Pitch,double Tempo)
    {
        internal static RenderKey Of(Stem stem,Song source) =>
            new(stem.File,stem.Channels,stem.Frames,stem.Role=="Music"?source.Semitones:0,source.Tempo);

        internal long Bytes => checked((long)Math.Round(Frames/Tempo)*Channels*4+(Frames+127)/128*4);
    }
    sealed record PreparedLane(Pcm Samples,WavePeaks Plot,long Written);
    sealed record Bank(string SetId,Dictionary<RenderKey,PreparedLane> Data,long Bytes);
    Bank? prepared;
    static Dictionary<RenderKey,Stem> UniqueSources(TrackSet set)
    {
        var targets=new Dictionary<RenderKey,Stem>();
        foreach(var s in set.Songs)
            foreach(var stem in s.Stems)targets.TryAdd(RenderKey.Of(stem,s),stem);
        return targets;
    }
    static long Budget =>Math.Min(3L<<30,GC.GetGCMemoryInfo().TotalAvailableMemoryBytes/4);
    static string SizeOf(long bytes)=>bytes<1024*1024?"under 1 MB":$"{Math.Ceiling(bytes/(1024d*1024d)):N0} MB";
    void PreparationChoices()
    {
        if(!CanEdit())return;
        if(prepared!=null){
            Confirm("Release prepared stems?",$"Free {SizeOf(prepared.Bytes)} of reserved audio. The current song stays loaded and saved files stay intact.","Release audio",()=>{prepared=null;Draw();});
            return;
        }
        if(!ready || song==null){ShowNotice("Load a song and resolve any missing audio before preparing the set.",true);return;}
        var sources=UniqueSources(set);
        if(sources.Count==0){ShowNotice("This set has no audio files to prepare.");return;}
        long bytes=sources.Keys.Sum(k=>k.Bytes);
        if(bytes>Budget){ShowNotice($"This set needs {SizeOf(bytes)}. The quick-change limit on this computer is {SizeOf(Budget)}. Load songs individually.",true,true);return;}
        Confirm("Prepare every song?", $"Keep about {SizeOf(bytes)} of audio in memory for quick song changes. Pitch and tempo are processed now. Changing the source audio or opening another set releases this preparation.", "Prepare set",()=>_=PrepareAll());
    }
    async Task PrepareAll()
    {
        if(!CanEdit()||!ready||song==null)return;
        var request=UniqueSources(set);
        long bytes=request.Keys.Sum(k=>k.Bytes);
        if(bytes>Budget || bytes==0)return;
        busy=true;activity="Preparing set";cancel=new CancellationTokenSource();
        var token=cancel.Token;
        Draw();
        try{
            var bank=new Dictionary<RenderKey,PreparedLane>();
            foreach(var item in request)
            {
                var key=item.Key;
                activity=$"Preparing stem {bank.Count+1} of {request.Count}";
                if(activityLabel!=null)activityLabel.Text=activity;
                token.ThrowIfCancellationRequested();
                var value=await Task.Run(()=>{
                    token.ThrowIfCancellationRequested();
                    var samples=library.Decode(set,item.Value);
                    var wave=new WavePeaks(samples);
                    if(key.Tempo!=1 || key.Pitch!=0)samples=Stretch.Render(samples,key.Tempo,key.Pitch,token);
                    long lastWrite=File.GetLastWriteTimeUtc(Path.Combine(library.Root,set.Id,key.File)).Ticks;
                    return new PreparedLane(samples,wave,lastWrite);
                },token);
                bank.Add(key,value);
            }
            token.ThrowIfCancellationRequested();
            prepared=new Bank(set.Id,bank,bytes);
            ShowNotice($"Set prepared. {SizeOf(bytes)} held in memory for quick song changes.");
        }catch(Exception e){
            prepared=null;
            ShowNotice(e is OperationCanceledException?"Set preparation canceled.":e.Message,true,true);
        }finally{cancel.Dispose();cancel=null;busy=false;Draw();}
    }
    bool UsePrepared(Song next)
    {
        if(prepared==null)return false;
        if(prepared.SetId!=set.Id||!prepared.Data.Keys.ToHashSet().SetEquals(UniqueSources(set).Keys))
        {
            prepared=null;return false;
        }
        var buffers=new Pcm[next.Stems.Count];
        var peaks=new WavePeaks[buffers.Length];
        try{
            for(int i=0;i<next.Stems.Count;i++)
            {
                var entry=next.Stems[i];
                var lane=prepared.Data[RenderKey.Of(entry,next)];
                var meta=new FileInfo(LocalFiles.LocalPath(Path.Combine(library.Root,set.Id,entry.File)));
                if(!meta.Exists || meta.Length!=CanonicalWave.Size(entry) || meta.LastWriteTimeUtc.Ticks!=lane.Written)
                {prepared=null;return false;}
                buffers[i]=lane.Samples;
                peaks[i]=lane.Plot;
            }
        }
        catch(Exception e)when(e is IOException or UnauthorizedAccessException){prepared=null;return false;}
        audio=buffers;waves=peaks;
        return true;
    }
}

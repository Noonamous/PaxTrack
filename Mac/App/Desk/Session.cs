using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.Platform.Storage;

namespace PaxTrack;

internal sealed partial class Desk
{
    bool Save(bool report=false)
    {
        saveTimer.Stop();
        if(!booted)return false;
        try{
            library.Save(set);files.Remember(set);dirty=false;savingFailed=false;
            if(saveState!=null){saveState.Text="Saved";saveState.Foreground=Faint;}
            if(report)ShowNotice("Set saved.");
            return true;
        }catch(Exception e){
            savingFailed=dirty=true;
            if(saveState!=null){saveState.Text="Unsaved";saveState.Foreground=Danger;}
            ShowNotice("Save failed. "+e.Message,true,true);
            return false;
        }
    }
    void Changed(bool immediate=false)
    {
        dirty=true;
        if(saveState!=null && !savingFailed)saveState.Text="Saving…";
        saveTimer.Stop();
        if(immediate)Save();else saveTimer.Start();
    }

    static void RememberEdit(List<byte[]> list,byte[] entry)
    {
        list.Add(entry);
        while(list.Count>36 || list.Count>1 && list.Sum(b=>(long)b.Length)>16*1024*1024)list.RemoveAt(0);
    }

    void Snapshot()
    {
        RememberEdit(undo,JsonSerializer.SerializeToUtf8Bytes(set));
        redo.Clear();
    }

    async void Undo(bool forward=false)
    {
        var from=forward?redo:undo;
        if(busy || mix.Playing || host.Armed || HasOverlay || from.Count==0)return;
        var data=from[^1];from.RemoveAt(from.Count-1);
        RememberEdit(forward?undo:redo,JsonSerializer.SerializeToUtf8Bytes(set));
        set=JsonSerializer.Deserialize<TrackSet>(data)!;
        await LoadSong(set.Songs.FirstOrDefault(s=>s.Id==set.SelectedSongId)??set.Songs.FirstOrDefault());
        ShowNotice(forward?"Change reapplied.":"Change undone.");
    }

    bool CanEdit(bool allowArmed=false)
    {
        if(busy||closing)return false;
        if(mix.Playing || (host.Armed && !allowArmed)){
            ShowNotice(host.Armed && !allowArmed?"Stop and disarm output before editing.":"Stop playback before editing.",true);
            return false;
        }
        return true;
    }

    void ResetEngine()
    {
        ready=false;
        mix.Stop();
        host.Flush();
        LeavePlaybackLatency();
        mix.Load(new Song(),[]);
        resumePaused=false;pendingA=null;missing.Clear();loadProblem=null;
        audio=[];waves=[];
        ResetZoom();
    }

    async Task LoadSong(Song? next,bool save=true,long? at=null)
    {
        if(busy||closing)return;
        ResetEngine();
        song=next;
        set.SelectedSongId=next?.Id??"";
        if(next==null)
        {
            if(host.Armed)Disarm(false);
            prepared=null;StopStage();
            if(save)Changed(true);
            Draw();
            return;
        }
        if(host.Device is OutputDevice endpoint && (RunOrder.OutputProblem(next,endpoint.Channels)!=null || !armReviewed.Contains(RouteStamp(next))))
        {
            Disarm(false);
            ShowNotice("Output disarmed. Review this song’s routing before arming.",true,true);
        }
        busy=true;
        activity="Preparing "+next.Title;
        cancel=new CancellationTokenSource();
        var token=cancel.Token;
        try{
            if(!UsePrepared(next))
            {
                Draw();
                var loaded=await Task.Run(()=>PrepareSong(next,token),token);
                if(closing)return;
                audio=loaded.buffers;waves=loaded.peaks;missing.AddRange(loaded.errors);
            }
            if(missing.Count>0)
            {
                if(host.Armed)Disarm(false);
                loadProblem="Missing or unreadable audio. "+string.Join("  ",missing.Take(2));
                ShowNotice(loadProblem+" Replace the affected stem before playback.",true,true);
            }
            else {
                mix.Load(next,audio);
                if(at!=null)mix.Seek(Math.Clamp(at.Value,0,next.Frames-1));
                ready=true;
            }
        }
        catch(Exception e)
        {
            if(host.Armed)Disarm(false);
            loadProblem=e is OperationCanceledException?"Preparation canceled.":e.Message;
            ShowNotice(loadProblem+" Choose Reload to try again.",true,true);
        }
        finally{
            busy=false;cancel.Dispose();cancel=null;
            if(!ready)StopStage();
            if(save)Changed(true);
            if(!closing)Draw();
        }
    }

    (Pcm[] buffers,WavePeaks[] peaks,List<string> errors) PrepareSong(Song target,CancellationToken ct)
    {
        var result=new Pcm[target.Stems.Count];
        var issues=new List<string>();
        var plots=new WavePeaks[result.Length];
        if(ShowCheck.PreparationProblem(target) is string problem)throw new InvalidOperationException(problem);
        var decoded=new Dictionary<(string file,int shift),(Pcm buffer,WavePeaks plot)>();
        for(int k=0;k<target.Stems.Count;k++)
        {
            ct.ThrowIfCancellationRequested();
            var stem=target.Stems[k];
            int shift=stem.Role=="Music"?target.Semitones:0;
            try{
                if(!decoded.TryGetValue((stem.File,shift),out var entry)){
                    var source=library.Decode(set,stem);
                    var plot=new WavePeaks(source);
                    var pcm=(target.Tempo==1 && shift==0)?source:Stretch.Render(source,target.Tempo,shift,ct);
                    entry=(pcm,plot);
                    decoded.Add((stem.File,shift),entry);
                }
                result[k]=entry.buffer;plots[k]=entry.plot;
            }
            catch(Exception e) when(e is IOException or InvalidDataException or UnauthorizedAccessException)
            {
                issues.Add($"{stem.Name} — {e.Message}");
                result[k]=new Pcm([],1);plots[k]=new WavePeaks(result[k]);
            }
        }
        return (result,plots,issues);
    }

    void ReloadMap(bool keepPosition=true)
    {
        if(song==null)return;
        if(!ready){_=LoadSong(song,true);return;}
        var pos=mix.Position;
        mix.Load(song,audio);
        if(keepPosition)mix.Seek(Math.Clamp(pos,0,song.Frames-1));
        pendingA=null;resumePaused=false;
        Changed(true);Draw();
    }

    void MixChanged(bool flush=false)
    {
        if(song==null||busy)return;
        // Recreate faders and toggles on the next screen change.
        viewsDirty=true;
        if(ready)mix.Update(song);
        if(flush && host.Armed)host.Flush();
        Changed();
    }

    void ChooseSong(Song destination)
    {
        if(busy)return;
        if(song==destination && ready){if(page is Page.Sets or Page.Outputs or Page.Help)Go(Page.Tracks);return;}
        void Pick(){
            if(page is Page.Sets or Page.Outputs or Page.Help)page=Page.Tracks;
            if(mix.Playing){mix.Stop();host.Flush();}
            _=LoadSong(destination);
        }
        if(mix.Playing)Confirm("Change song?", $"Stop playback and prepare “{destination.Title}”. The next song waits for Play.", "Stop and change", Pick);
        else Pick();
    }
    void NextSong(int offset)
    {
        if(song==null||busy)return;
        int i=set.Songs.IndexOf(song)+offset;
        if(i>=0 && i<set.Songs.Count)ChooseSong(set.Songs[i]);
    }

    void MoveSong(Song item,int delta)
    {
        if(!CanEdit())return;
        int i=set.Songs.IndexOf(item);
        if(i<0||i+delta<0||i+delta>=set.Songs.Count)return;
        Snapshot();set.Songs.RemoveAt(i);set.Songs.Insert(i+delta,item);Changed(true);Draw();
    }
    void CopySong(Song item)
    {
        if(!CanEdit())return;
        if(set.Songs.Count>=256){ShowNotice("This set already contains 256 songs.",true);return;}
        Snapshot();
        var copy=RunOrder.Clone(item);copy.Id=Guid.NewGuid().ToString("N");
        copy.Title=item.Title[..Math.Min(249,item.Title.Length)]+" (copy)";
        set.Songs.Insert(set.Songs.IndexOf(item)+1,copy);Changed(true);Draw();
    }
    void RemoveSong(Song item)
    {
        if(!CanEdit())return;
        Confirm("Remove song?", $"Remove “{item.Title}” from this set. Its source files stay in the library.", "Remove song",()=>{
            Snapshot();int index=set.Songs.IndexOf(item);set.Songs.RemoveAt(index);
            if(item==song)_=LoadSong(set.Songs.Count==0?null:set.Songs[Math.Min(index,set.Songs.Count-1)]);
            else {Changed(true);Draw();}
        },true);
    }

    async Task SwitchSet(TrackSet choice,string? note=null)
    {
        if(busy)return;
        StopStage();
        prepared=null;undo.Clear();redo.Clear();set=choice;
        if(!panic)ClearNotice();
        page=Page.Tracks;
        await LoadSong(choice.Songs.FirstOrDefault(s=>s.Id==choice.SelectedSongId)??choice.Songs.FirstOrDefault(),false);
        if(string.IsNullOrEmpty(loadProblem))
        {
            try{files.Remember(set);}catch(Exception ex){ShowNotice(ex.Message,true,true);}
            if(note!=null)ShowNotice(note,true,true);
        }
    }
    BackupProgress? transfer;
    Border? transferBar;
    TextBlock? transferText;

    void ShowTransfer()
    {
        if(transfer is not BackupProgress state || transferBar==null || transferText==null)return;
        double fraction=state.TotalBytes==0 ? 0 : Math.Clamp((double)state.Bytes/state.TotalBytes,0,1);
        transferBar.Width=360*fraction;
        transferText.Text=state.TotalFiles==0 ? "Checking the set" :
            state.Files==state.TotalFiles ? "Finishing the transfer" :
            $"{Math.Floor(100*fraction):0}%    ·    File {state.Files+1} of {state.TotalFiles}";
    }
    async Task<TrackSet?> TransferBackup(string path,bool exporting)
    {
        if(!CanEdit())return null;
        using var operation=new CancellationTokenSource();
        cancel=operation;busy=true;
        activity=exporting?"Exporting backup":"Importing backup";
        transfer=new BackupProgress();
        Draw();
        var progress=new Progress<BackupProgress>(state=>{
            if(!ReferenceEquals(cancel,operation) || shutdown || operation.IsCancellationRequested)return;
            transfer=state;
            ShowTransfer();
        });
        try{
            var token=operation.Token;
            if(exporting){
                await Task.Run(()=>library.Export(set,path,token,progress),token);
                if(!panic)ShowNotice("Saved a portable backup to "+path);
                return null;
            }
            return await Task.Run(()=>library.Import(path,token,progress),token);
        }
        catch(OperationCanceledException){
            if(!panic)ShowNotice(exporting?"Export canceled. No backup was created.":"Import canceled. The current set is unchanged.");
            return null;
        }
        catch(Exception e){if(!panic)ShowNotice(e.Message,true,true);return null;}
        finally {
            transfer=null;transferBar=null;transferText=null;
            busy=false;cancel=null;
            if(!shutdown && !closing)Draw();
        }
    }

    void OpenSet(SetInfo item)
    {
        if(!CanEdit()||dirty&&!Save())return;
        if(item.Error!=null){ShowNotice(item.Error,true,true);return;}
        try{_=SwitchSet(library.Open(item.Id),library.LastRecovery);}
        catch(Exception e){ShowNotice(e.Message,true,true);}
    }

    static readonly FilePickerFileType BackupType=new("PaxTrack set"){Patterns=["*.paxtrack"]};
    async void ExportSet()
    {
        if(!CanEdit())return;
        if(dirty)Save(); // A failed local save must not prevent an independent rescue export.
        string suggested=new(set.Name.Select(ch=>ch<' '||"\\/:*?\"<>|".Contains(ch)?'-':ch).Take(90).ToArray());
        var chosen=await StorageProvider.SaveFilePickerAsync(new(){Title="Export a portable set",SuggestedFileName=suggested+"-"+DateTime.Now.ToString("yyyyMMdd-HHmmss"),
            DefaultExtension="paxtrack",FileTypeChoices=[BackupType],ShowOverwritePrompt=false});
        if(chosen?.TryGetLocalPath() is not string path || shutdown || !CanEdit())return;
        if(File.Exists(path)){ShowNotice("Choose a new filename to keep the existing backup.",true);return;}
        _=TransferBackup(path,true);
    }

    async void ImportSet()
    {
        if(!CanEdit()||dirty&&!Save())return;
        var chosen=await StorageProvider.OpenFilePickerAsync(new(){Title="Import a portable set",FileTypeFilter=[BackupType]});
        if(LocalPaths(chosen) is not [string path] || shutdown || !CanEdit())return;
        var imported=await TransferBackup(path,false);
        if(imported!=null && !panic && !closing && !shutdown)await SwitchSet(imported);
    }

    void RestoreLast()
    {
        if(!CanEdit()||dirty&&!Save())return;
        Confirm("Restore previous save?", "Replace this set with its last different revision. The library keeps a backup of the current revision.", "Restore previous",()=>{
            try { _=SwitchSet(library.RestorePrevious(set.Id),library.LastRecovery); }
            catch(Exception e){ ShowNotice(e.Message,true,true); }
        });
    }
}

using System.Text.RegularExpressions;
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
    // Registered type identifiers let the open panel offer files whatever their name.
    static readonly FilePickerFileType[] AudioTypes=[new("Audio stems"){
        Patterns=["*.wav","*.wave","*.flac","*.mp3","*.m4a","*.aac"],
        AppleUniformTypeIdentifiers=["com.microsoft.waveform-audio","org.xiph.flac","public.mp3","com.apple.m4a-audio","public.aac-audio"]}];
    async void PickStems()
    {
        if(!CanEdit())return;
        if(song==null){ShowNotice("Add a song before importing audio.",true);return;}
        var target=song;
        var chosen=await StorageProvider.OpenFilePickerAsync(new(){Title="Choose aligned stems you have permission to use",FileTypeFilter=AudioTypes,AllowMultiple=true});
        if(song==target && !shutdown)ConfirmImport(LocalPaths(chosen));
    }

    void ConfirmImport(string[] paths)
    {
        if(paths.Length==0||song==null||!CanEdit())return;
        if(paths.Any(path=>Path.GetExtension(path).Equals(".wma",StringComparison.OrdinalIgnoreCase))){
            ShowNotice("macOS cannot decode WMA. Export a WAV or FLAC file and import that.",true,true);return;
        }
        if(song.Stems.Count+paths.Length>64){ShowNotice("A song can hold up to 64 stems.",true);return;}
        var names=Stack();
        names.AddItem(Para("Use recordings you own or have permission to use. Files are copied into this set. Aligned WAV or FLAC files give the most reliable sync.",14).Space(0,0,0,12));
        foreach(var file in paths.Take(7))names.AddItem(Label(Path.GetFileName(file),14,Text,true).Space(0,3));
        if(paths.Length>7)names.AddItem(Label($"Plus {paths.Length-7} more",13,Faint).Space(0,3));
        names.AddItem(Para("Check each stem’s role and routing before arming. Detected guide and click stems start with their outputs off.",13).Space(0,12,0,0));
        Panel(paths.Length==1?"Import this stem?":$"Import {paths.Length} stems?",names,"Import stems",()=>{
            Dismiss();_=ImportAudio(paths);return true;
        });
    }

    static void Classify(Stem stem)
    {
        string text=stem.Name.ToLowerInvariant().Replace('_',' ').Replace('-',' ');
        if(Regex.IsMatch(text,@"\b(click|metronome|count\s*in|countoff|sync\s*pulse)\b"))stem.Role="Click";
        else if(Regex.IsMatch(text,@"\b(cues?|guide|guides|talkback|director|spoken|count)\b"))stem.Role="Guide";
        else if(Regex.IsMatch(text,@"\b(drums?|perc|percussion|kick|snare|cymbals?|hats?|toms?)\b"))stem.Role="Rhythm";
        if(stem.Role is "Click" or "Guide"){stem.Output=0;stem.Stereo=false;}
    }

    async Task ImportAudio(string[] paths,Stem? replace=null)
    {
        if(!CanEdit()||song==null||paths.Length<1)return;
        var target=song;
        int count=target.Stems.Count;
        if((replace==null?count+paths.Length:count)>64)throw new InvalidOperationException("Use up to 64 stems.");
        busy=true;activity=replace==null?"Importing stems":"Replacing stem";
        cancel=new CancellationTokenSource();
        var token=cancel.Token;
        Draw();
        var added=new List<Stem>();
        try{
            foreach(var path in paths){
                token.ThrowIfCancellationRequested();
                var stem=await Task.Run(()=>library.ImportStem(set,path),token);
                Classify(stem);added.Add(stem);
            }
            token.ThrowIfCancellationRequested();
        }
        catch(Exception ex){
            ShowNotice(ex is OperationCanceledException?"Import canceled. No stems were added.":"No stems were added. "+ex.Message,true,true);return;
        }
        finally{
            busy=false;cancel.Dispose();cancel=null;Draw();
        }
        Snapshot();
        if(replace==null)target.Stems.AddRange(added);
        else{
            var first=added[0];
            replace.File=first.File;replace.Frames=first.Frames;replace.Channels=first.Channels;
            if(first.Role is "Guide" or "Click"){replace.Role=first.Role;replace.Output=0;replace.Stereo=false;}
        }
        long length=target.Stems.Max(s=>s.Frames);
        if(target.Sections.Count==1 && (count==0||replace!=null))target.Frames=length;
        else target.Frames=Math.Max(length,count==0?target.Sections[^1].Start+Clock.Frames(.1):target.Frames);
        target.Frames=Math.Min(target.Frames,SetRules.MaxFrames);
        page=Page.Tracks;
        if(!Save()){ShowNotice("Import is in memory only. Export a backup before closing.",true,true);}
        await LoadSong(target,false);
        if(!ready||savingFailed)return;
        var info=new List<string>();
        if(added.Any(s=>s.Output==0))info.Add("Guide and click routes are off. Assign a monitor in Mixer.");
        if(target.Stems.Any(s=>s.Frames!=target.Frames))info.Add("Stem lengths differ. Shorter stems end in silence.");
        if(paths.Any(path=>Path.GetExtension(path).ToLowerInvariant() is ".mp3" or ".m4a" or ".aac"))
            info.Add("Compressed files can include encoder padding. Check alignment.");
        if(info.Count>0)ShowNotice(string.Join(" ",info),true,true);
        else ShowNotice(replace==null?$"Imported {added.Count} {(added.Count==1?"stem":"stems")}.":"Stem replaced.");
    }

    void StemMenu(Control owner,Stem stem)
    {
        if(song==null)return;
        int i=song.Stems.IndexOf(stem);
        var options=new List<Option>{
            new("edit","Edit stem",()=>EditStem(stem)),
            new("outputs","Route output",()=>RouteStem(stem)),
            new("replace","Replace audio",()=>ReplaceStem(stem))
        };
        if(i>0)options.Add(new("up","Move up",()=>MoveStem(stem,-1)));
        if(i<song.Stems.Count-1)options.Add(new("down","Move down",()=>MoveStem(stem,1)));
        options.Add(new("remove","Remove stem",()=>RemoveStem(stem),true));
        Menu(owner,options.ToArray());
    }
    void MoveStem(Stem stem,int delta)
    {
        if(!CanEdit()||song==null)return;
        int i=song.Stems.IndexOf(stem);if(i<0||i+delta<0||i+delta>=song.Stems.Count)return;
        Snapshot();song.Stems.RemoveAt(i);song.Stems.Insert(i+delta,stem);
        _=LoadSong(song,true,mix.Position);
    }
    void RemoveStem(Stem stem)
    {
        if(!CanEdit()||song==null)return;
        Confirm("Remove stem?", $"Remove “{stem.Name}” from the mix. Your original file stays untouched.","Remove stem",()=>{
            Snapshot();song.Stems.Remove(stem);_=LoadSong(song,true,mix.Position);
        },true);
    }
    async void ReplaceStem(Stem stem)
    {
        if(!CanEdit())return;
        var target=song;
        var chosen=await StorageProvider.OpenFilePickerAsync(new(){Title="Replace with permitted local audio",FileTypeFilter=AudioTypes});
        if(LocalPaths(chosen) is not [string path] || shutdown || song!=target || !CanEdit())return;
        Confirm("Replace this stem?", $"Use “{Path.GetFileName(path)}” instead of “{stem.Name}”. Only use audio you own or have permission to use.","Replace audio",()=>_=ImportAudio([path],stem));
    }

    static StackPanel Choices(string label,IReadOnlyList<string> values,int initial,Action<int> select)
    {
        var row=new WrapPanel();
        var buttons=new List<Button>();
        void Set(int index)
        {
            for(int i=0;i<buttons.Count;i++)ToggleTint(buttons[i],i==index);
            select(index);
        }
        for(int i=0;i<values.Count;i++)
        {
            int k=i;
            var button=Chip(values[k],label+" "+values[k],()=>Set(k),Math.Max(48,values[k].Length*8+22),32);
            buttons.Add(button);
            row.AddItem(button.Space(0,0,6,5));
        }
        Set(initial);
        return Stack(Label(label,13,Soft,true).Space(0,0,0,7),row).Space(0,4,0,11);
    }
    void EditStem(Stem stem)
    {
        if(!CanEdit()||song==null)return;
        var grid=Stack();
        var name=FieldInput(grid,"Stem name",stem.Name);
        string[] roles=["Music","Rhythm","Guide","Click"];int role=Array.IndexOf(roles,stem.Role);
        grid.AddItem(Choices("Role",roles,role,i=>role=i));
        var db=FieldInput(grid,"Level in dB",Rate(stem.Db),7);
        var pan=FieldInput(grid,"Pan from −100 to 100",Rate(stem.Pan*100),8);
        grid.AddItem(Para("Pitch changes affect music only. Changing a stem to guide or click switches its output off until you route it.",13));
        Panel("Edit stem",grid,"Apply",()=>{
            var label=Required(name);double amount=Number(db,-60,6),balance=Number(pan,-100,100)/100;
            Snapshot();
            if(stem.Role!=roles[role]&&roles[role] is "Click" or "Guide"){stem.Output=0;stem.Stereo=false;}
            stem.Name=label;stem.Role=roles[role];stem.Db=amount;stem.Pan=balance;
            Dismiss();_=LoadSong(song,true,mix.Position);return true;
        },focus:name);
    }
    void RouteStem(Stem stem)
    {
        if(!CanEdit()||song==null)return;
        bool pair=stem.Stereo;
        int channel=stem.Output;
        var content=Stack();
        content.AddItem(Para(stem.Name+"    "+(stem.Channels==2?"Stereo source":"Mono source"),15).Space(0,0,0,14));
        var picks=new WrapPanel();
        var preview=Label("",14,Blue,true);
        void Fill(){
            picks.Children.Clear();
            for(int i=0;i<=(pair?31:32);i++){
                int k=i;
                string title=k==0?"Off":pair?$"{k}–{k+1}":k.ToString();
                var choice=Chip(title,"Send to "+title,()=>{channel=k;Fill();},pair?65:44,30);
                ToggleTint(choice,channel==k);
                if(selectedDevice!=null && k>0 && k+(pair?1:0)>selectedDevice.Channels)choice.Opacity=.46;
                picks.AddItem(choice.Space(0,0,6,6));
            }
            preview.Text=channel==0?"No output":selectedDevice!=null&&channel+(pair?1:0)>selectedDevice.Channels?
                "Unavailable on the selected device":pair?$"Stereo to channels {channel} and {channel+1}":$"Mono to channel {channel}";
        }
        content.AddItem(Choices("Send",["Mono","Stereo"],pair?1:0,i=>{pair=i==1;if(pair&&channel>31)channel=0;Fill();}));
        content.AddItem(picks);content.AddItem(preview.Space(0,8,0,0));
        Panel("Route stem",content,"Apply route",()=>{
            Snapshot();stem.Stereo=pair;stem.Output=channel;MixChanged();Draw();return true;
        },width:555);
    }

    void ClickOptions()
    {
        if(song==null||!CanEdit())return;
        var content=Stack();
        var lane=FieldInput(content,"Click channel (0 is off)",song.ClickOutput.ToString(),2);
        var level=FieldInput(content,"Click level in dB",Rate(song.ClickDb),7);
        var bars=FieldInput(content,"Count-in bars",song.CountIn.ToString(),1);
        content.AddItem(Para("Count-in plays on this channel even if the click is off. Keep guides and click out of the main mix.",14));
        Panel("Click and count-in",content,"Apply",()=>{
            int channel=(int)Number(lane,0,32,true);
            double volume=Number(level,-60,0);
            int count=(int)Number(bars,0,4,true);
            if(channel==0 && count>0)throw new ArgumentException("Assign a channel or set count-in to zero.");
            Snapshot();song.ClickOutput=channel;song.ClickDb=volume;song.CountIn=count;
            if(channel==0)song.Click=false;
            MixChanged();Draw();return true;
        },focus:lane);
    }
}

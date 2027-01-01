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

internal sealed partial class Desk
{
    Control SetsView()
    {
        var layout=GridOf("*","auto *");
        var header=layout.At(GridOf("* auto auto"));
        header.At(Label("Sets",32,Text,true));
        header.At(ActionButton("Import backup",ImportSet,"import",color:Soft).Space(0,0,8,0),1);
        header.At(ActionButton("New set",NewSet,"add",true),2);
        var content=layout.At(GridOf("1.3* 1*").Space(0,26,0,16),0,1);
        var list=Stack();
        content.At(Scroll(list).Space(0,0,32,0));
        var search=list.AddItem(new TextBox{Height=39,Background=Raised,BorderBrush=Raised});
        search.NameFor("Find a set","Find by set name");
        var placeholder=Label("Find a set",14,Faint);placeholder.IsHitTestVisible=false;
        var searchGrid=GridOf();
        list.Children.Remove(search);searchGrid.At(search);searchGrid.At(placeholder.Space(14,0));
        list.AddItem(searchGrid.Space(0,0,0,18));
        var entries=Stack();list.AddItem(entries);
        IReadOnlyList<SetInfo> items;
        try{items=library.List();}
        catch(Exception e){items=[];list.AddItem(Para(e.Message,14,Danger));}
        void Populate()
        {
            entries.Children.Clear();
            string find=search.Text??"";
            placeholder.IsVisible=find.Length==0;
            foreach(var item in items.Where(x=>x.Name.Contains(find,StringComparison.CurrentCultureIgnoreCase))){
                bool current=item.Id==set.Id;
                var grid=GridOf("41 * auto","auto auto");
                grid.At(Icon("sets",21,current?Blue:Soft),0,0,1,2);
                grid.At(Label(item.Name,16,current?Blue:Text,true),1);
                var detail=item.Error??(item.Recovered?"Backup available":$"{item.SongCount} {(item.SongCount==1?"song":"songs")}    {item.SavedUtc.ToLocalTime():MMM d, yyyy   h:mm tt}");
                grid.At(Label(detail,13,item.Recovered||item.Error!=null?Caution:Soft).Space(0,4,0,0),1,1);
                grid.At(Icon(current?"check":"right",17,current?Blue:Faint).Space(7,0),2,0,1,2);
                var btn=Tap(grid,item.Name,()=>OpenSet(item),item.Error??"Open "+item.Name);
                btn.Height=77;btn.Padding=new(6,0,8,0);btn.Background=current?Picked:Clear;btn.Tag="row";
                entries.AddItem(btn.Space(0,2));
            }
            if(entries.Children.Count==0)entries.AddItem(Para("No matching sets.").Space(0,10));
        }
        search.TextChanged+=(_,_)=>Populate();Populate();
        var details=Stack();
        details.AddItem(Label(set.Name,23,Text,true));
        if(set.Notes.Length>0)details.AddItem(Para(set.Notes,14).Space(0,9,0,14));
        void Tool(string name,string icon,Action action)
        {
            var button=ActionButton(name,action,icon,color:Text,height:41);
            button.HorizontalContentAlignment=HorizontalAlignment.Left;
            button.Tag="row";details.AddItem(button);
        }
        Tool("Open tracks","tracks",()=>Go(Page.Tracks));
        Tool("Edit set","edit",EditSet);
        Tool("Add song","add",NewSong);
        details.AddItem(Rule().Space(0,12));
        Tool(prepared==null?"Prepare set":"Release prepared audio","tracks",PreparationChoices);
        Tool("Save now","save",()=>Save(true));
        Tool("Export backup","backup",ExportSet);
        Tool("Restore previous save","history",RestoreLast);
        details.AddItem(Para("A portable backup includes the set and its audio files. Share only material you have permission to distribute.",13,Soft).Space(0,14));
        details.AddItem(Label("Local library",13,Faint,true));
        var path=new TextBox{Text=library.Root,IsReadOnly=true,TextWrapping=TextWrapping.Wrap,Background=Clear,BorderBrush=Clear,Padding=Zero,Foreground=Soft,FontSize=13};
        details.AddItem(path.NameFor("Library folder").Space(0,5,0,0));
        content.At(Box(Scroll(details),Surface,19,23),1);
        return layout;
    }
    Control HelpView()
    {
        var layout=GridOf("*","auto *");
        var top=layout.At(GridOf("* auto"));
        top.At(Label("Using PaxTrack",31,Text,true));
        top.At(Label("Mac alpha    0.1.0",13,Soft),1);
        var main=layout.At(GridOf("1.2* 1*").Space(0,26,0,14),0,1);
        var subjects=Stack();
        main.At(Scroll(subjects).Space(0,0,35,0));
        void Part(string title,string text)
        {
            subjects.AddItem(Label(title,19,Text,true));
            subjects.AddItem(Para(text,14).Space(0,7,8,23));
        }
        Part("Start a rehearsal","Open Sets and create a set. Add a song, enter its source tempo and drop aligned stems onto Tracks. The included soundcheck uses synthetic signals. Play starts silently until you arm an output.");
        Part("Prepare stems","Use WAV or FLAC files exported from the same start point. macOS decodes MP3, M4A and AAC files, which can add padding. WMA is not supported. Shorter stems finish in silence. Input files stay untouched.");
        Part("Edit the timeline","Click a waveform to seek. Drag to loop a range. Hold Command and scroll, or pinch, to zoom. Right-click or Control-click a section to edit its marker or cue. The first marker stays at zero.");
        Part("Arrange a song","Use the section plus buttons to append steps. Choose the pass count to repeat a step. During playback, select a step to queue it at the next section boundary. Select it again to cancel. Shift-click to jump immediately.");
        Part("Mix and route","Select a stem name to edit its role or route. Mute wins over solo. Double-click a fader to reset it. The metronome operates independently of stem solo. A count-in uses its click channel even when the click is off.");
        Part("Change speed or pitch","Open song settings while stopped and disarmed. Tempo applies to every stem. Transposition affects Music only. The source key is a label. Check timing and sound quality before using transformed audio.");
        Part("Prepare song changes","Prepare set keeps a copy of the rendered audio in memory so a new song can be cued quickly. Preparation is optional and lasts only for this set and session. A song waits for Play after a change.");
        Part("Connect an interface","Open Outputs, select a device and review the entire set. Verify that guide and click channels cannot reach the audience. Arm only after checking the console. Press Escape for an emergency stop. Reset from Outputs.");
        Part("Recover a set","Changes save locally. Sets can restore the previous revision. Export a portable backup before changing computers. Importing creates a separate copy.");
        Part("Stage cues","Stage displays the current cue and next section. Open a separate window and move it to a stage display yourself. F11 or Control-Command-F toggles full screen. Sharing is optional and read-only. Nothing sends live commands.");
        Part("Your files","PaxTrack runs locally. No sign-in or subscription is required. The code license, dependency notices and operator guide are inside the app. Choose Guide and Licenses in the Help menu.");
        var keys=Stack(Label("Keyboard",20,Text,true).Space(0,0,0,13));
        void KeyRow(string title,string key)
        {
            var row=GridOf("* auto");
            row.At(Label(title,14,Soft));row.At(Label(key,14,Text,true).Space(6,0),1);
            keys.AddItem(row.Space(0,8));
        }
        KeyRow("Emergency stop","Esc");KeyRow("Play or pause","Space");KeyRow("Stop and cue","Home");
        KeyRow("Skip five seconds","←   →");KeyRow("Change song","⌘ ←   →");
        KeyRow("Queue adjacent step","[   ]");KeyRow("Loop section","L");KeyRow("Set A, B or clear","R");
        KeyRow("Click on or off","C");KeyRow("Add marker","M");KeyRow("New song","⌘ N");KeyRow("Import stems","⌘ I");
        KeyRow("Save","⌘ S");KeyRow("Undo or redo","⌘ Z   ⇧ ⌘ Z");KeyRow("Switch view","1 – 6");KeyRow("Help","F1");
        keys.AddItem(Para("Press Enter to activate a focused button. Space controls playback outside forms.",13,Faint).Space(0,14,0,0));
        main.At(Box(Scroll(keys),Surface,18,22),1);
        return layout;
    }
}

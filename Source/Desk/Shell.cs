using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Automation;

namespace PaxTrack;

internal sealed partial class Desk
{
    TextBlock saveState=null!;
    readonly List<Action> railSelection=[];
    void DrawRail()
    {
        railSelection.Clear();
        rail.Children.Clear();
        rail.Width=wide?185:68;
        var nav=rail.At(GridOf("*","auto * auto").Space(9,10,9,13));
        var head=Stack();
        if(wide)
        {
            var brand=GridOf("* auto");
            brand.At(Row(Logo(29),Label("PaxTrack",20,Dove,true).Space(5,0,0,0)).Space(6,4));
            brand.At(IconButton("panelOpen","Collapse navigation",()=>{railOverride=false;Adapt();},30,Soft,17),1);
            head.AddItem(brand.Space(0,2,0,24));
        }else{
            head.AddItem(Logo(29).Space(0,8,0,11));
            var expander=head.AddItem(IconButton("panel","Expand navigation",()=>{
                if(ActualWidth>=1210){railOverride=true;Adapt();}
                else {listOverride=!showList;Adapt();}
            },36,Soft,18).Space(0,0,0,18));
            if(ActualWidth<1210)expander.NameFor("Toggle set list","Toggle set list");
        }
        nav.At(head);
        var entries=Stack();
        nav.At(Scroll(entries),0,1);
        var bottom=Stack(); nav.At(bottom,0,2);

        void Entry(Panel target,Page destination,string glyph,string title,string shortcut)
        {
            var row=GridOf(wide?"32 * 18":"*");
            var normal=row.At(Icon(glyph,20,Soft));
            var current=row.At(Icon(glyph,20,Blue));
            var caption=wide?row.At(Label(title,14,Soft,true).Space(6,0,0,0),1):null;
            var dot=Icon("dot",16,Blue);
            if(wide)row.At(dot,2);else row.At(dot.Align(HorizontalAlignment.Center,VerticalAlignment.Bottom).Space(0,0,0,-15));
            var b=Tap(row,title,()=>Go(destination),$"{title}   {shortcut}");
            b.Height=wide?42:48;b.Tag="row";
            bool? selected=null;
            void Highlight(){
                bool active=page==destination;
                if(selected==active)return;
                selected=active;
                normal.Visibility=active?Visibility.Hidden:Visibility.Visible;
                current.Visibility=dot.Visibility=active?Visibility.Visible:Visibility.Hidden;
                if(caption!=null)caption.Foreground=active?Blue:Soft;
                b.Background=active&&wide?BlueBack:Clear;
            }
            Highlight();
            railSelection.Add(Highlight);
            if(wide)b.Padding=new(7,0,5,0);
            target.Children.Add(b.Space(0,1));
        }
        Entry(entries,Page.Tracks,"tracks","Tracks","1");
        Entry(entries,Page.Mixer,"mixer","Mixer","2");
        Entry(entries,Page.Arrange,"arrange","Arrange","3");
        Entry(entries,Page.Stage,"stage","Stage","4");
        entries.AddItem(Rule().Space(wide?8:10,12));
        Entry(entries,Page.Outputs,"outputs","Outputs","5");
        Entry(entries,Page.Sets,"sets","Sets","6");
        Entry(bottom,Page.Help,"help","Help","F1");
    }

    void DrawTitle()
    {
        titlebar.Children.Clear();
        var g=titlebar.At(GridOf("auto auto * auto auto auto auto auto auto"));
        if(!wide)g.At(Label("PaxTrack",14,Dove,true).Space(narrow?22:29,0,16,0));
        saveState=g.At(Label(savingFailed?"Unsaved":dirty?"Saving…":"Saved",12,savingFailed?Danger:Faint).Space(wide?29:0,0,0,0),1);
        var context=Row();
        if(prepared!=null)context.AddItem(Label("Set prepared",12,Blue).Space(16,0));
        pressureLabel=context.AddItem(Label("",12,Caution,true).Space(12,0));
        pressureLabel.ToolTip="Open Outputs to check rendering time and late buffers.";
        pressureLabel.Visibility=Visibility.Collapsed;
        PaintPressure();
        if(stageSharing && (page!=Page.Stage||busy))context.AddItem(ActionButton("Stop sharing",StageConsent,"link",color:Blue,size:12,height:28).Space(9,0));
        g.At(context.Align(HorizontalAlignment.Left),2);
        var output=ActionButton(host.Armed?"Output armed":panic?"Output stopped":"Silent rehearsal",
            ()=>Go(Page.Outputs), host.Armed?"volume":"silent",color:host.Armed?Caution:panic?Danger:Soft,size:13,height:31);
        output.ToolTip=host.Device?.Name??"Output setup and channel routing";
        g.At(output,3);
        var emergency=ActionButton("Panic",()=>EmergencyStop(),"panic",color:Danger,size:13,height:31);
        emergency.ToolTip="Stop and disarm every output   Esc";
        g.At(emergency.Space(5,0,14,0),4);
        Button SystemButton(string glyph,string title,Action what)
        {
            var b=IconButton(glyph,title,what,32,Soft,15).Size(43,33);
            b.Tag="chip";return b;
        }
        g.At(SystemButton("min","Minimize",()=>WindowState=WindowState.Minimized),5);
        g.At(SystemButton(WindowState==WindowState.Maximized?"restore":"max","Maximize or restore",MaximizeOrRestore),6);
        g.At(SystemButton("close","Close PaxTrack",Close).Space(0,0,6,0),7);
    }

    FrameworkElement SetList()
    {
        var pane=GridOf("*","auto auto * auto");
        pane.Space(narrow?13:20,10,3,10);
        var top=GridOf("* auto");
        var open=GridOf("* auto");
        open.At(Label(set.Name,19,Text,true));
        open.At(Icon("down",16,Soft).Space(6,0,0,0),1);
        var switcher=Tap(open,"Choose a set",()=>Go(Page.Sets),set.Name+"   Open sets");
        switcher.Tag="row";switcher.Height=42;
        top.At(switcher.Space(8,0,0,0));
        Button more=null!;
        more=IconButton("more","Set options",()=>Menu(more,
            new("edit","Edit set",EditSet),new("add","New set",NewSet),new("save","Save now",()=>Save(true)),
            new("backup","Export backup",ExportSet),new("history","Restore previous",RestoreLast),
            new("panelOpen","Hide set list",()=>{listOverride=false;Adapt();})),32,Soft);
        top.At(more,1);
        pane.At(top);
        var running=set.Songs.Sum(s=>RunOrder.Duration(s)/s.Tempo);
        pane.At(Label($"{set.Songs.Count} {(set.Songs.Count==1?"song":"songs")}    {TimeText((long)running)}",13,Faint).Space(9,2,0,22),0,1);
        var rows=Stack();
        for(int i=0;i<set.Songs.Count;i++)
        {
            var s=set.Songs[i];
            bool current=s==song;
            var info=GridOf("21 * auto","auto auto");
            info.At(current?Icon("tracks",16,Blue):Label((i+1).ToString(),13,Faint),0,0,1,2);
            info.At(Label(s.Title,15,current?Blue:Text,true).Space(5,1,3,1),1);
            info.At(Label($"{Rate(s.Bpm*s.Tempo)} bpm    {s.BeatsPerBar}/4",12,Soft).Space(5,3,2,1),1,1);
            info.At(Label(TimeText(RunOrder.Duration(s),s.Tempo),12,current?Blue:Faint),2,1);
            var button=Tap(info,s.Title,()=>ChooseSong(s),s.Title+"   Right-click for song options");
            button.Height=63;button.IsEnabled=!busy;button.Tag="row";
            button.Background=current?Picked:Clear;button.Padding=new(10,0,10,0);
            button.PreviewMouseRightButtonUp+=(_,e)=>{SongMenu(button,s);e.Handled=true;};
            button.PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Apps){SongMenu(button,s);e.Handled=true;}};
            rows.AddItem(button.Space(0,2));
        }
        rows.AddItem(ActionButton("Add song",NewSong,"add",color:Soft,height:36).Align(HorizontalAlignment.Left).Space(0,10));
        pane.At(Scroll(rows),0,2);
        var footer=GridOf("* auto");
        footer.At(ActionButton("Set notes",EditSet,"notes",color:Soft,size:13,height:34).Align(HorizontalAlignment.Left));
        footer.At(IconButton("panelOpen","Hide set list",()=>{listOverride=false;Adapt();},34,Soft,17),1);
        pane.At(footer.Space(0,10,0,0),0,3);
        return pane;
    }

    FrameworkElement SongHeader(Song current)
    {
        var g=GridOf("* auto","auto auto");
        var heading=GridOf("auto * auto");
        if(!showList)heading.At(IconButton("panel","Show set list",()=>{
            if(wide&&ActualWidth<1300)railOverride=false;
            listOverride=true;Adapt();
        },34,Soft).Space(0,0,8,0));
        var name=heading.At(Label(current.Title,narrow?29:34,Text,true),1);
        name.ToolTip=current.Title;
        var menu=IconButton("more","Song options",()=>{},34,Soft);
        menu.Click+=(_,_)=>SongMenu(menu,current);
        heading.At(menu.Space(7,0,0,0),2);
        heading.HorizontalAlignment=HorizontalAlignment.Left;
        g.At(heading);
        var extra=Row();
        if(page==Page.Tracks || page==Page.Mixer){
            extra.AddItem(ActionButton("Import stems",PickStems,"add",outline:true,height:37));
        }
        if(page==Page.Arrange)extra.AddItem(ActionButton("Add marker",AddMarker,"flag",outline:true));
        if(page==Page.Stage)extra.AddItem(ActionButton(stageSharing?"Stop sharing":"Share cues",StageConsent,"link",outline:true));
        g.At(extra,1,0);
        var meta=Row();
        var tempo=ActionButton($"{Rate(current.Bpm*current.Tempo)} bpm",EditSong,"click",color:Soft,size:13,height:32);
        tempo.Padding=new(3,0,10,0);
        meta.AddItem(tempo);
        meta.AddItem(ActionButton($"{current.BeatsPerBar}/4",EditSong,color:Soft,size:13,height:32));
        if(current.Key.Length>0)
        {
            string shown=current.Key.Length>14?current.Key[..13]+"…":current.Key;
            meta.AddItem(ActionButton("Source "+shown,EditSong,color:Soft,size:13,height:32));
        }
        meta.AddItem(ActionButton($"{Rate(current.Tempo*100)}%",EditSong,color:current.Tempo==1?Soft:Blue,size:13,height:32).NameFor("Change tempo","Change tempo and pitch"));
        meta.AddItem(ActionButton($"Pitch {current.Semitones:+0;-0;0}",EditSong,color:current.Semitones==0?Soft:Blue,size:13,height:32));
        if(current.Notes.Length>0)meta.AddItem(IconButton("notes","Song notes",EditSong,31,Soft,16));
        g.At(meta,0,1,2);
        return g.Space(0,0,0,shortDesk?6:15);
    }
    void SongMenu(FrameworkElement owner,Song s)
    {
        int index=set.Songs.IndexOf(s);
        var choices=new List<Option>();
        if(s==song){choices.Add(new("edit","Edit song",EditSong));choices.Add(new("import","Import stems",PickStems));}
        if(index>0)choices.Add(new("up","Move up",()=>MoveSong(s,-1)));
        if(index<set.Songs.Count-1)choices.Add(new("down","Move down",()=>MoveSong(s,1)));
        choices.Add(new("copy","Duplicate song",()=>CopySong(s)));
        choices.Add(new("remove","Remove from set",()=>RemoveSong(s),true));
        Menu(owner,choices.ToArray());
    }
}

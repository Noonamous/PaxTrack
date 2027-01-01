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
    int zoom=1;
    long zoomOrigin;
    double scrollTop,stripScroll;
    long? dragStart,dragEnd;
    readonly List<Action> updateStrips=[];
    void ResetZoom(){zoom=1;zoomOrigin=0;scrollTop=stripScroll=0;dragStart=dragEnd=null;}
    void Zoom(int direction,long? midpoint=null)
    {
        if(song==null||!ready||busy)return;
        int next=direction==0?1:Math.Clamp(direction>0?zoom*2:zoom/2,1,64);
        var span=Math.Max(1,song.Frames/next);
        if(next>zoom && span<Clock.Frames(.1))return;
        var around=midpoint??mix.Position;
        zoomOrigin=Math.Clamp(around-span/2,0,song.Frames-span);
        zoom=next;Draw();
    }
    void ShiftView(int direction)
    {
        if(song==null)return;
        long visible=song.Frames/zoom;
        zoomOrigin=Math.Clamp(zoomOrigin+direction*visible*3/4,0,song.Frames-visible);
        Draw();
    }

    Control TracksView(Song s)
    {
        if(!ready && (waves.Length!=s.Stems.Count || loadProblem!=null && missing.Count==0))
            return Empty("Preparation stopped",loadProblem??"Reload this song to continue.","Reload",()=>_=LoadSong(s));
        updateStrips.Clear();
        int control=narrow?188:218;
        long span=Math.Max(1,s.Frames/zoom);
        var panel=GridOf("*","auto * auto");
        var header=panel.At(GridOf($"{control} * 10","35 28"));
        var marker=header.At(ActionButton("Add marker",AddMarker,"flag",color:Soft,size:13,height:33).Align(HorizontalAlignment.Left));
        marker.Padding=new(3,0,8,0);
        var zoomBar=header.At(Row(),0,1);
        zoomBar.AddItem(IconButton("zoomOut","Zoom out",()=>Zoom(-1),28,Soft,16)).IsEnabled=zoom>1;
        zoomBar.AddItem(Chip($"{zoom}×","Fit full song",()=>Zoom(0),39,23));
        zoomBar.AddItem(IconButton("zoomIn","Zoom in at playhead",()=>Zoom(1),28,Soft,16)).IsEnabled=zoom<64;
        if(zoom>1){
            zoomBar.AddItem(IconButton("back","Earlier",()=>ShiftView(-1),25,Soft,15));
            zoomBar.AddItem(IconButton("right","Later",()=>ShiftView(1),25,Soft,15));
        }
        var sections=header.At(GridOf(),1);
        sections.ClipToBounds=true;
        sections.ColumnDefinitions.Clear();
        var playOrder=RunOrder.Steps(s);
        var included=playOrder.Select(step=>step.SectionId).ToHashSet();
        foreach(var region in s.Sections){
            long first=Math.Max(zoomOrigin,region.Start),end=Math.Min(zoomOrigin+span,RunOrder.End(s,region));
            if(end<=first)continue;
            int column=sections.ColumnDefinitions.Count;
            sections.ColumnDefinitions.Add(new ColumnDefinition{Width=new GridLength((end-first)/(double)span,GridUnitType.Star)});
            var text=Label(region.Name,13,Soft,true);text.ClipToBounds=true;
            var behavior=included.Contains(region.Id)?"Click to cue at the next boundary.":"Omitted from the play order.";
            var button=Tap(text,region.Name,()=>SectionJump(region),
                $"{region.Name}    {TimeText(region.Start,s.Tempo,true)}\n{behavior} Shift-click to jump now. Right-click to edit.");
            button.Tag="chip";button.Padding=new(9,0,6,0);
            button.OnSecondaryClick(()=>MarkerForm(region));button.OnMenuKey(()=>MarkerForm(region));
            sections.At(button.Space(0,0,2,1),column);
            Paint(()=>{
                var active=RunOrder.At(s,mix.Position)==region;
                int queued=mix.Queued;
                var selected=queued>=0 && playOrder.ElementAtOrDefault(queued)?.SectionId==region.Id;
                button.Background=active?BlueBack:selected?AmberBack:Raised;
                text.Foreground=active?Blue:selected?Caution:Soft;
            });
        }
        var rule=header.At(new Ruler(zoomOrigin,span,s.Tempo),1,1);
        TrackInteractions(rule,span);
        var list=GridOf("* 10");
        panel.At(list,0,1);
        var lanes=Stack();
        var viewport=list.At(Scroll(lanes),0,0,2);
        viewport.VerticalScrollBarVisibility=ScrollBarVisibility.Visible;
        double lastTop=scrollTop;
        viewport.ScrollChanged+=(_,_)=>{if(viewport.IsLoaded)lastTop=scrollTop=viewport.VerticalOffset;};
        viewport.Loaded+=(_,_)=>viewport.ScrollToVerticalOffset(lastTop);
        var head=header.At(new Needle(zoomOrigin,span,true),1,1);
        var needle=list.At(new Needle(zoomOrigin,span).Space(control,0,0,0));
        Paint(()=>{
            long pointer=dragEnd??mix.Position;
            long a=dragStart!=null && dragEnd!=null?Math.Min(dragStart.Value,dragEnd.Value):
                pendingA??(mix.RangeEnd>0?mix.RangeStart:-1);
            long b=dragStart!=null && dragEnd!=null?Math.Max(dragStart.Value,dragEnd.Value):mix.RangeEnd;
            head.SetPosition(pointer,a,b);needle.SetPosition(pointer,a,b);
        });
        var rows=new List<Control>();
        for(int index=0;index<s.Stems.Count;index++){
            int k=index;
            var stem=s.Stems[index];
            var row=GridOf($"{control} *");
            var data=row.At(new SignalLane(s,stem,waves[index],zoomOrigin,span),1);
            TrackInteractions(data,span);
            data.OnSecondaryClick(()=>StemMenu(data,stem));
            var controls=row.At(GridOf("* auto auto","auto auto").Align(HorizontalAlignment.Stretch).Space(0,0,14,0));
            var name=Tap(Label(stem.Name,15,Text,true),stem.Name,()=>{},$"{stem.Name}    Output {RunOrder.Route(stem)}");
            name.HorizontalContentAlignment=HorizontalAlignment.Stretch;
            name.Tag="chip";name.Height=shortDesk?23:28;
            name.Click+=(_,_)=>StemMenu(name,stem);
            controls.At(name.Space(0,0,6,0));
            var mute=controls.At(Chip("M","Mute "+stem.Name,()=>MixSwitch(stem,true),27,shortDesk?22:24),1);
            var solo=controls.At(Chip("S","Solo "+stem.Name,()=>MixSwitch(stem,false),27,shortDesk?22:24).Space(4,0,0,0),2);
            var level=controls.At(Label(DbText(stem.Db),13,Soft).Align(HorizontalAlignment.Right),1,1,2);
            var levelGroup=controls.At(GridOf("*","22 3").Space(0,0,10,0),0,1);
            var meter=levelGroup.At(new Meter(false).Space(4,0),0,1);
            var fader=levelGroup.At(Fader(stem.Name+" level",-60,6,stem.Db,v=>{
                stem.Db=v;level.Text=DbText(v);MixChanged(v<=-60);
            }));
            RegisterFader(fader);
            row.At(Rule().Align(HorizontalAlignment.Stretch,VerticalAlignment.Bottom).Space(0,0,14,0));
            updateStrips.Add(()=>{
                ToggleTint(mute,stem.Mute,Danger,RedBack);ToggleTint(solo,stem.Solo,Caution,AmberBack);
                bool dim=stem.Mute||s.Stems.Exists(t=>t.Solo)&&!stem.Solo||stem.Output==0;
                data.SetDim(dim);level.Foreground=dim?Faint:Soft;
            });
            Paint(()=>meter.Signal(mix.Peak(k)));
            rows.Add(row);
            lanes.AddItem(row);
        }
        foreach(var update in updateStrips)update();
        if(s.Stems.Count==0){
            var helper=Empty("Add your audio","Drop aligned stems here or import local files. You can also rehearse with just the click.","Import stems",PickStems);
            list.At(helper);
        }
        void Fit()
        {
            double room=Math.Max(0,list.ActualHeight);
            double height=Math.Clamp(Math.Floor(room/Math.Max(1,rows.Count)),shortDesk?48:64,140);
            foreach(var row in rows)row.Height=height;
            needle.Height=Math.Min(room,height*rows.Count);
            needle.VerticalAlignment=VerticalAlignment.Top;
        }
        list.SizeChanged+=(_,_)=>Fit();Fit();
        var guide=panel.At(GridOf("auto * auto","auto auto").Space(0,shortDesk?3:12,0,1),0,2);
        guide.At(Icon("flag",16,Blue).Space(2,0,9,0));
        var textCue=guide.At(Label("",14,Soft),1);
        guide.At(ActionButton("Arrange",()=>Go(Page.Arrange),"arrange",color:Soft,size:13,height:31),2);
        Paint(()=>{
            string message=RunOrder.At(s,mix.Position).Cue;
            string value=message.Length>0?message:s.Notes.Length>0?s.Notes:"";
            if(textCue.ToolTip as string!=value){
                textCue.Text=value.ReplaceLineEndings(" ");textCue.ToolTip=value;
            }
        });
        return panel;
    }
    void TrackInteractions(Control lane,long span)
    {
        lane.Cursor=new Cursor(StandardCursorType.Cross);lane.Focusable=true;
        long AtPoint(Point point)=>zoomOrigin+(long)Math.Round(Math.Clamp(point.X/Math.Max(1,lane.ActualWidth),0,1)*span);
        double grab=0;
        bool Holding(PointerEventArgs e)=>ReferenceEquals(e.Pointer.Captured,lane);
        lane.PointerPressed+=(_,e)=>{
            if(!ready||busy||!e.GetCurrentPoint(lane).Properties.IsLeftButtonPressed)return;
            var p=e.GetPosition(lane);grab=p.X;
            e.Pointer.Capture(lane);dragStart=dragEnd=AtPoint(p);e.Handled=true;
        };
        lane.PointerMoved+=(_,e)=>{if(Holding(e) && dragStart!=null)dragEnd=AtPoint(e.GetPosition(lane));};
        lane.PointerReleased+=(_,e)=>{
            if(!Holding(e) || dragStart==null)return;
            var p=e.GetPosition(lane);
            long start=dragStart.Value,end=AtPoint(p);
            dragStart=dragEnd=null;
            e.Pointer.Capture(null);e.Handled=true;
            if(Math.Abs(p.X-grab)>5)SetLoopRange(Math.Min(start,end),Math.Max(start,end));
            else Seek(end);
        };
        lane.PointerCaptureLost+=(_,_)=>{dragStart=dragEnd=null;};
        lane.AddHandler(PointerWheelChangedEvent,(_,e)=>{
            if(e.KeyModifiers!=Command)return;
            e.Handled=true;
            if(ZoomGesture(e.Delta.Y,1))Zoom(Math.Sign(e.Delta.Y),AtPoint(e.GetPosition(lane)));
        },RoutingStrategies.Tunnel);
        lane.AddHandler(PointerTouchPadGestureMagnifyEvent,(_,e)=>{
            e.Handled=true;
            if(ZoomGesture(e.Delta.X,.3))Zoom(Math.Sign(e.Delta.X),AtPoint(e.GetPosition(lane)));
        },RoutingStrategies.Tunnel);
    }
    // A wheel notch is one event. A trackpad sends dozens of small ones, so each zoom level
    // needs a full unit of travel, or the first movement after a pause.
    double zoomTravel;
    long zoomTime=-1000;
    bool ZoomGesture(double amount,double unit)
    {
        long now=uptime.ElapsedMilliseconds;
        bool fresh=now-zoomTime>280;
        zoomTime=now;
        if(amount==0)return false;
        if(fresh||Math.Sign(amount)!=Math.Sign(zoomTravel))zoomTravel=0;
        zoomTravel+=amount;
        if(!fresh && Math.Abs(zoomTravel)<unit)return false;
        zoomTravel=0;
        return true;
    }
    void MixSwitch(Stem stem,bool mute)
    {
        if(busy || song==null)return;
        Snapshot();
        if(mute)stem.Mute=!stem.Mute;else stem.Solo=!stem.Solo;
        MixChanged(true);
        foreach(var update in updateStrips)update();
    }
    void RegisterFader(Slider slider)
    {
        slider.AddHandler(PointerPressedEvent,(_,e)=>{
            if(e.GetCurrentPoint(slider).Properties.IsLeftButtonPressed)Snapshot();
        },RoutingStrategies.Tunnel);
        slider.AddHandler(KeyDownEvent,(_,e)=>{
            if(!repeating && e.Key is Key.Up or Key.Down or Key.Right or Key.Left or Key.Home or Key.End)Snapshot();
        },RoutingStrategies.Tunnel);
    }
}

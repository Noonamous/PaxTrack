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
    long? pendingA;
    void DrawTransport()
    {
        transport.Children.Clear();
        transport.Background=Rail;
        transport.Height=shortDesk?74:89;
        var g=transport.At(GridOf("auto auto * auto auto"));
        g.Space(narrow?14:25,0,narrow?16:29,0);
        var buttons=Row();
        g.At(buttons);
        int index=song==null?-1:set.Songs.IndexOf(song);
        var previous=buttons.AddItem(IconButton("prev","Previous song",()=>NextSong(-1),35,Soft,19));
        previous.IsEnabled=index>0&&!busy;
        var stop=buttons.AddItem(IconButton("stop","Stop and cue   Home",Stop,36,Text,22));
        var toggle=buttons.AddItem(IconButton("play","Play or pause   Space",Play,49,Ink,22).Space(5,0));
        toggle.Background=Text;
        var next=buttons.AddItem(IconButton("next","Next song",()=>NextSong(1),36,Soft,19));
        next.IsEnabled=index>=0 && index<set.Songs.Count-1&&!busy;
        bool canPlay=ready && !busy && song!=null;
        stop.IsEnabled=toggle.IsEnabled=canPlay;
        bool? played=null;
        var display=Stack();
        var elapsed=display.AddItem(Label("0:00.0",narrow?21:24,Text,true));
        var remaining=display.AddItem(Label("",12,Soft));
        g.At(display.Size(102).Align(HorizontalAlignment.Center).Space(narrow?8:22,0,3,0),1);
        var status=g.At(GridOf("*","auto auto").Align(HorizontalAlignment.Stretch).Space(7,0,10,0),2);
        var current=status.At(Label("",16,Text,true));
        var following=status.At(Label("",12,Soft).Space(0,2,0,0),0,1);
        var extra=g.At(Row(),3);
        var loop=extra.AddItem(IconButton("loop","Loop this section   L",ToggleLoop,38,Soft,20).Space(2,0));
        var range=extra.AddItem(Chip("A–B","Mark A, mark B, then clear range   R",Range,47,33).Space(3,0));
        var click=extra.AddItem(IconButton("click","Toggle click   C",ToggleClick,38,Soft,20));
        var settings=extra.AddItem(IconButton("down","Click and count-in settings",ClickOptions,27,Soft,15));
        loop.IsEnabled=range.IsEnabled=click.IsEnabled=settings.IsEnabled=canPlay;
        var master=GridOf("auto * auto","auto auto");
        g.At(master.Size(narrow?162:212).Align(HorizontalAlignment.Center).Space(narrow?12:24,0,0,0),4);
        master.At(Label("Master",12,Soft,true));
        var masterText=master.At(Label(DbText(song?.MasterDb??-6),12,Soft),2);
        var meter=master.At(new Meter(false){Height=5}.Space(0,5,0,0),0,1,2);
        var fader=Fader("Master level in dB",-60,0,song?.MasterDb??-6,n=>{
            if(song==null)return;
            song.MasterDb=n;masterText.Text=DbText(n);MixChanged(n<=-60);
        });
        RegisterFader(fader);fader.IsEnabled=canPlay;
        master.At(fader.Space(0,4,0,0),0,1,3);
        Grid.SetRow(meter,2);
        master.RowDefinitions.Add(new RowDefinition{Height=GridLength.Auto});
        Grid.SetColumnSpan(meter,3);
        var now=song;
        following.NameFor("Following section");
        bool? wasLoop=null,wasClick=null;
        long shownTenths=-1;
        if(now!=null)remaining.Text=$"of {TimeText(now.Frames,now.Tempo)}";
        string? lastRange=null;
        Paint(()=>{
            if(played!=mix.Playing)
            {
                played=mix.Playing;toggle.Content=Icon(played==true?"pause":"play",22,Ink);
                toggle.NameFor(played==true?"Pause":"Play",played==true?"Pause   Space":panic?"Reset panic before playing":"Play   Space");
            }
            meter.Signal(mix.MasterPeak);masterText.Foreground=mix.Clipped>0?Danger:Soft;
            if(now==null||busy||!ready)
            {
                current.Text=busy?"Preparing":loadProblem!=null?"Playback unavailable":"No song selected";
                following.Text=busy?"":loadProblem??"Add a song to begin";
                return;
            }
            var status=mix.StageStatus(now,host.Armed);
            var tenths=(long)(status.SourceFrame*10d/Clock.Rate/now.Tempo);
            if(shownTenths!=tenths){
                shownTenths=tenths;
                elapsed.Text=TimeText(status.SourceFrame,now.Tempo,true);
            }
            string passes=status.Passes>1?$"   {status.Pass}/{status.Passes}":"";
            int queued=status.QueuedStep??-1;
            string nextName=status.NextSection??"End";
            current.Text=panic?"Output stopped":status.CountRemaining>0?$"Count-in    {status.CountRemaining}":status.Transport=="ended"?"End of song":status.Section+passes;
            following.Text=panic?"Open Outputs to reset":mix.RangeEnd>0?$"{TimeText(mix.RangeStart,now.Tempo,true)} – {TimeText(mix.RangeEnd,now.Tempo,true)}":
                queued>=0?"Queued    "+nextName:mix.Loop?"Looping section":mix.Ended?"Press Play to restart":$"Next    {nextName}";
            following.Foreground=queued>=0||mix.RangeEnd>0?Blue:Soft;
            if(wasLoop!=mix.Loop){
                wasLoop=mix.Loop;loop.Background=mix.Loop?BlueBack:Clear;
                loop.Content=Icon("loop",20,mix.Loop?Blue:Soft);
            }
            var rangeLabel=mix.RangeEnd>0?"Clear":pendingA!=null?"Set B":"A–B";
            if(lastRange!=rangeLabel){
                lastRange=rangeLabel;((TextBlock)range.Content!).Text=rangeLabel;ToggleTint(range,pendingA!=null||mix.RangeEnd>0);
            }
            if(wasClick!=now.Click){
                wasClick=now.Click;
                click.Background=now.Click?BlueBack:Clear;click.Content=Icon("click",20,now.Click?Blue:Soft);
            }
        });
    }

    void Play()
    {
        if(!ready||busy||song==null||HasOverlay||CheckAudioFault())return;
        if(panic){Go(Page.Outputs);ShowNotice("Reset the emergency stop before playing.",true);return;}
        if(mix.Playing)
        {
            mix.Pause();QuietTransport();resumePaused=true;return;
        }
        if(host.Device is OutputDevice active && (!armReviewed.Contains(RouteStamp(song))||RunOrder.OutputProblem(song,active.Channels)!=null))
        {
            EmergencyStop("Routing changed. Review outputs.");return;
        }
        try{
            if(!host.Running){
                // A dead endpoint must never turn the next Play into a silent clock.
                if(CheckAudioFault())return;
                engineFault=null;
                host.StartDiscard(32);
            }
            if(host.Fault!=null)throw new InvalidOperationException(host.Fault);
            EnterPlaybackLatency();
            mix.Play(!resumePaused && song.CountIn>0);
            if(playPrompt)ClearNotice();
            resumePaused=false;
        }catch(Exception ex){EmergencyStop(ex.Message);}
    }
    void QuietTransport()
    {
        // Retain an explicitly reviewed endpoint, but do not run a silent
        // rehearsal timer or keep its scheduler registration idle.
        if(host.Discarding)host.Panic();
        else host.Flush();
        LeavePlaybackLatency();
    }
    void Stop()
    {
        mix.Stop();QuietTransport();resumePaused=false;
    }
    void Relocate(Action move)
    {
        if(!ready||busy)return;
        bool restart=mix.Playing;
        mix.Pause();move();host.Flush();
        if(restart && host.Running && !panic && host.Fault==null && !mix.Ended)mix.Play();
        else LeavePlaybackLatency();
        resumePaused=false;
    }
    void Seek(long frame)
    {
        if(song==null)return;
        Relocate(()=>mix.Seek(Math.Clamp(frame,0,song.Frames-1)));
    }
    void Jump(int step)
    {
        if(!ready||busy||song==null)return;
        if(mix.Playing && held!=KeyModifiers.Shift)
        {
            if(mix.RangeEnd>0){ShowNotice("Clear the A–B range before queuing a section.",true);return;}
            mix.Queue(mix.Queued==step?-1:step);
        }else Relocate(()=>mix.Jump(step));
    }
    void SectionJump(Section section)
    {
        if(song==null)return;
        int k=RunOrder.Steps(song).FindIndex(s=>s.SectionId==section.Id);
        if(k>=0){Jump(k);return;}
        if(mix.Playing && held!=KeyModifiers.Shift){
            ShowNotice("This section is outside the play order. Shift-click to jump immediately.",true);
            return;
        }
        Seek(section.Start);
    }
    void StepRelative(int delta)
    {
        if(song==null)return;
        int n=RunOrder.Steps(song).Count;
        int index=Math.Clamp(mix.StepIndex+delta,0,n-1);
        Jump(index);
    }
    void ToggleLoop()
    {
        if(!ready||busy)return;
        if(mix.RangeEnd>0)mix.ClearRange();
        pendingA=null;mix.Loop=!mix.Loop;
    }
    void SetLoopRange(long start,long end)
    {
        if(!ready||busy||song==null)return;
        start=Math.Clamp(start,0,song.Frames);end=Math.Clamp(end,0,song.Frames);
        if(end-start<Clock.Frames(.025)){ShowNotice("Choose a range at least 25 ms long.",true);return;}
        pendingA=null;
        Relocate(()=>{mix.Loop=false;mix.SetRange(start,end);mix.Seek(start);});
    }
    void Range()
    {
        if(!ready||busy)return;
        if(mix.RangeEnd>0){mix.ClearRange();pendingA=null;return;}
        if(pendingA==null){pendingA=mix.Position;return;}
        if(mix.Position==pendingA){pendingA=null;return;}
        SetLoopRange(Math.Min(pendingA.Value,mix.Position),Math.Max(pendingA.Value,mix.Position));
    }
    static bool ClickSharesHouse(Song current)=>current.Stems.Any(t=>t.Role is "Music" or "Rhythm" && t.Output>0 &&
        (t.Output==current.ClickOutput || t.Stereo&&t.Output+1==current.ClickOutput));
    void ToggleClick()
    {
        if(!ready||busy||song==null)return;
        if(!song.Click && (song.ClickOutput==0||host.Armed && (song.ClickOutput>(host.Device?.Channels??0)||ClickSharesHouse(song)&&!reviewedClicks.Contains(RouteStamp(song)))))
        {
            ShowNotice("Choose an isolated click channel or review shared outputs before enabling click.",true);
            return;
        }
        song.Click=!song.Click;
        MixChanged(!song.Click);
    }
    void EmergencyStop(string? reason=null)
    {
        if(shutdown)return;
        cancel?.Cancel();mix.Pause();host.Panic();mix.Stop();LeavePlaybackLatency();
        panic=true;resumePaused=false;armReviewed.Clear();reviewedClicks.Clear();
        Dismiss();StopStage();
        ShowNotice(reason==null?"Emergency stop. Output is disarmed. Reset in Outputs to rehearse again.":"Audio stopped. "+reason,true,true);
        Draw();
    }
    void Disarm(bool redraw=true)
    {
        if(playPrompt)ClearNotice();
        mix.Pause();host.Panic();LeavePlaybackLatency();
        armReviewed.Clear();reviewedClicks.Clear();resumePaused=false;
        if(redraw)Draw();
    }
    // Avalonia reports modifiers with each input event, and has no repeat flag.
    KeyModifiers held;
    bool repeating;
    readonly HashSet<Key> keysDown=[];
    static readonly KeyModifiers Command=OperatingSystem.IsMacOS()?KeyModifiers.Meta:KeyModifiers.Control;
    IInputElement? Focused=>FocusManager?.GetFocusedElement();
    void WatchInput()
    {
        AddHandler(PointerPressedEvent,(_,e)=>held=e.KeyModifiers,RoutingStrategies.Tunnel,true);
        AddHandler(PointerReleasedEvent,(_,e)=>held=e.KeyModifiers,RoutingStrategies.Tunnel,true);
        AddHandler(KeyUpEvent,(_,e)=>{held=e.KeyModifiers;keysDown.Remove(e.Key);},RoutingStrategies.Tunnel,true);
        Deactivated+=(_,_)=>{held=KeyModifiers.None;keysDown.Clear();};
    }

    void HandleKeys(object? sender,KeyEventArgs e)
    {
        held=e.KeyModifiers;
        // macOS sends no key-up while Command is held, so never remember those keys.
        bool again=e.KeyModifiers.HasFlag(KeyModifiers.Meta)?keysDown.Contains(e.Key):!keysDown.Add(e.Key);
        repeating=Cocoa.KeyRepeats()??again;
        if(e.Handled||!booted||shutdown)return;
        var key=e.Key;
        if(key==Key.Escape){
            if(!repeating){
                if(mix.Playing||host.Armed||!HasOverlay&&!busy)EmergencyStop();
                else if(HasOverlay)Dismiss();
                else cancel?.Cancel();
            }
            e.Handled=true;return;
        }
        if(HasOverlay)
        {
            if(menuVisible && key is Key.Up or Key.Down){
                FocusManager?.TryMoveFocus(key==Key.Up?NavigationDirection.Previous:NavigationDirection.Next);e.Handled=true;
            }
            if(key==Key.Enter && !repeating && Focused is TextBox input && !input.AcceptsReturn)
            {submit?.Invoke();e.Handled=true;}
            return;
        }
        if(busy)return;
        if(Focused is TextBox)return;
        // On a Mac the menu bar claims these first, apart from the arrows.
        if(held==Command){
            if(repeating)return;
            switch(key){
                case Key.S:Save(true);break;
                case Key.N:NewSong();break;
                case Key.O:Go(Page.Sets);break;
                case Key.I:PickStems();break;
                case Key.Z:Undo();break;
                case Key.Y:Undo(true);break;
                case Key.Left:NextSong(-1);break;
                case Key.Right:NextSong(1);break;
                default:return;
            }
            e.Handled=true;return;
        }
        if(held==(Command|KeyModifiers.Shift) && key==Key.Z){if(!repeating)Undo(true);e.Handled=true;return;}
        if(held!=KeyModifiers.None)return;
        if(repeating && key is not (Key.Left or Key.Right)){e.Handled=key==Key.Space;return;}
        if(Focused is Slider && key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End)return;
        switch(key){
            case Key.Space:Play();break;
            case Key.Home:Stop();break;
            case Key.Left:Seek(mix.Position-Clock.Frames(5));break;
            case Key.Right:Seek(mix.Position+Clock.Frames(5));break;
            case Key.OemOpenBrackets:StepRelative(-1);break;
            case Key.OemCloseBrackets:StepRelative(1);break;
            case Key.L:ToggleLoop();break;
            case Key.R:Range();break;
            case Key.C:ToggleClick();break;
            case Key.M:AddMarker();break;
            case Key.F1:Go(Page.Help);break;
            case >=Key.D1 and <=Key.D6:Go((Page)(key-Key.D1));break;
            default:return;
        }
        e.Handled=true;
    }
}

using System.ComponentModel;
using System.Diagnostics;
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
using Avalonia.VisualTree;

namespace PaxTrack;

internal enum Page { Tracks, Mixer, Arrange, Stage, Outputs, Sets, Help }

internal sealed partial class Desk : Window
{
    readonly SessionFiles files;
    SetLibrary library => files.Library;
    TrackSet set=new();
    Song? song;
    readonly Mixer mix=new();
    readonly AudioHost host;
    readonly DispatcherTimer ticker=new(){Interval=TimeSpan.FromMilliseconds(33)};
    readonly DispatcherTimer saveTimer=new(){Interval=TimeSpan.FromMilliseconds(650)};
    readonly List<Action> repaint=[];
    readonly Grid screen=GridOf();
    readonly LayoutTransformControl scaler=new();
    readonly Grid shell=GridOf("auto *","44 auto * auto");
    readonly Grid workspace=GridOf("auto *");
    readonly Grid rail=GridOf();
    readonly Grid titlebar=GridOf();
    readonly Border notice=new(){IsVisible=false};
    readonly Grid transport=GridOf();
    readonly Grid overlay=GridOf();
    readonly List<byte[]> undo=[],redo=[];
    readonly List<string> missing=[];
    readonly Stopwatch uptime=Stopwatch.StartNew();
    IReadOnlyList<Pcm> audio=[];
    WavePeaks[] waves=[];
    Page page=Page.Tracks;
    bool? railOverride,listOverride;
    bool narrow,wide,showList,mini,shortDesk;
    bool booted,ready,dirty,closing,panic,shutdown,savingFailed,resumePaused;
    string? engineFault,loadProblem;
    long silentToastUntil;
    bool busy;
    string activity="";
    TextBlock? activityLabel;
    CancellationTokenSource? cancel;
    public bool CanCloseCleanly {get; private set;}

    internal Desk(SessionFiles session)
    {
        files=session;
        host=App.Testing ? new AudioHost(TestRenderer(),OpenVerificationSink) : new AudioHost(mix.Render);
        Title="PaxTrack"; Background=Ground;Foreground=Text;FontFamily=Face;FontSize=14;
        MinWidth=800;MinHeight=480;
        var area=Screens.Primary is {} display?display.WorkingArea.Size.ToSize(display.Scaling):new Size(1440,900);
        Width=Math.Min(1560,area.Width*.94);
        Height=Math.Min(970,area.Height*.92);
        WindowStartupLocation=WindowStartupLocation.CenterScreen;
        UseLayoutRounding=true;
        // Keep the standard close, minimize and zoom buttons. The rail leaves room for them.
        ExtendClientAreaToDecorationsHint=true;
        if(!OperatingSystem.IsMacOS())WindowDecorations=WindowDecorations.BorderOnly;
        if(App.Testing)
        {
            WindowStartupLocation=WindowStartupLocation.Manual;
            Position=new PixelPoint(-25000,-24000);ShowInTaskbar=false;ShowActivated=false;
            Width=1440;Height=900;
        }
        screen.Background=Ground;
        screen.At(shell);
        shell.At(rail,0,0,1,4);
        shell.At(titlebar,1);
        shell.At(notice,1,1);
        shell.At(workspace,1,2);
        shell.At(transport,1,3);
        screen.At(overlay);
        scaler.Child=screen;
        Content=scaler;
        overlay.IsVisible=false;
        rail.Background=Rail;
        titlebar.Background=Ground;
        titlebar.PointerPressed+=(_,e)=>{
            if(e.Handled || !e.GetCurrentPoint(titlebar).Properties.IsLeftButtonPressed)return;
            if(e.ClickCount==2)TitleBarAction();
            else if(!App.Testing)BeginMoveDrag(e);
        };
        Opened+=(_,_)=>Cocoa.ObserveSession(SuspendRehearsal);
        PropertyChanged+=(_,e)=>{
            if(e.Property==WindowStateProperty && booted){DrawRail();DrawTitle();}
        };
        SizeChanged+=(_,_)=>Adapt();
        Loaded+=async (_,_)=>await StartDesk();
        WatchInput();
        AddHandler(KeyDownEvent,HandleKeys,RoutingStrategies.Tunnel);
        Closing+=CloseDesk;
        Closed+=(_,_)=>{ShutdownAudio();Cocoa.ForgetSession();};
        DragDrop.SetAllowDrop(this,!App.Testing);
        DragDrop.AddDragOverHandler(this,(_,e)=>{
            e.DragEffects=e.DataTransfer.Contains(DataFormat.File) && AcceptsFiles?DragDropEffects.Copy:DragDropEffects.None;
            e.Handled=true;
        });
        DragDrop.AddDropHandler(this,(_,e)=>{
            if(AcceptsFiles && e.DataTransfer.TryGetFiles() is {} items)ConfirmImport(LocalPaths(items));
            e.Handled=true;
        });
        saveTimer.Tick+=(_,_)=>Save();
        ticker.Tick+=(_,_)=>Tick();
    }

    double ActualWidth=>ClientSize.Width;
    double ActualHeight=>ClientSize.Height;
    bool AcceptsFiles=>!busy && !HasOverlay && !host.Armed && !mix.Playing && song!=null;
    static string[] LocalPaths(IEnumerable<IStorageItem> items)=>items.Select(item=>item.TryGetLocalPath()).OfType<string>().ToArray();

    async Task StartDesk()
    {
        screen.At(Label("Opening PaxTrack…",17,Soft,true).Align(HorizontalAlignment.Center));
        try{
            string? warning=null;
            set=await Task.Run(()=>files.First(out warning));
            if(closing)return;
            screen.Children.RemoveAt(screen.Children.Count-1);
            booted=true;
            Adapt(false);
            var initial=set.Songs.FirstOrDefault(s=>s.Id==set.SelectedSongId)??set.Songs.FirstOrDefault();
            if(set.Songs.Count==0)page=Page.Sets;
            ticker.Start();
            await LoadSong(initial,false);
            if(files.Interrupted)warning="Recovered after an interrupted session. Output is disarmed. "+(warning??"");
            if(!string.IsNullOrWhiteSpace(warning))ShowNotice(warning,true,true);
            if(App.Testing)await VerifyDesk();
        }
        catch(Exception ex){
            ShutdownAudio();App.RecordFault(ex);
            if(!App.Testing)Cocoa.Alert("PaxTrack could not open",ex.Message);
            App.Quit(15);
        }
    }

    double contentScale=1;
    void Adapt(bool draw=true)
    {
        // At high desktop scaling some laptop work areas are under 600 logical pixels tall.
        double fit=Math.Min(1,Math.Min(ActualWidth/960d,ActualHeight/600d));
        if(fit>0 && Math.Abs(contentScale-fit)>.0001){
            contentScale=fit;
            scaler.LayoutTransform=fit==1?null:new ScaleTransform(fit,fit);
        }
        bool nextMini=ActualWidth<1130, nextNarrow=ActualWidth<1300,nextShort=ActualHeight<740;
        bool nextWide=(railOverride??ActualWidth>=1670)&&ActualWidth>=1210;
        bool nextList=(listOverride??!nextMini)&&(!nextWide||ActualWidth>=1300);
        bool changed=(narrow,wide,showList,mini,shortDesk)!=(nextNarrow,nextWide,nextList,nextMini,nextShort);
        shortDesk=nextShort;
        (narrow,wide,showList,mini)=(nextNarrow,nextWide,nextList,nextMini);
        if(booted && changed && draw)Draw();
    }

    void MaximizeOrRestore()=>WindowState=WindowState==WindowState.Normal?WindowState.Maximized:WindowState.Normal;
    void TitleBarAction()
    {
        // Follow the choice in System Settings under Desktop & Dock.
        string action=Cocoa.TitleBarAction();
        if(action=="Minimize")WindowState=WindowState.Minimized;
        else if(action!="None")MaximizeOrRestore();
    }

    void CloseDesk(object? sender,WindowClosingEventArgs e)
    {
        if(closing)return;
        if(busy && !shutdown)
        {
            cancel?.Cancel(); e.Cancel=true;
            ShowNotice("Finishing the current operation. Close again when it stops.",true);
            return;
        }
        if(booted&&!shutdown && dirty&&!Save())
        {
            e.Cancel=true;
            Confirm("Close without saving?", "The latest changes could not be saved. Closing discards those changes.", "Discard changes",()=>{
                dirty=false;closing=true;ShutdownAudio();Close();
            },true);
            return;
        }
        closing=true;
        CanCloseCleanly=booted && !savingFailed && !shutdown;
        ShutdownAudio();
    }
    public void ShutdownAudio()
    {
        if(shutdown)return;
        shutdown=true;
        try { mix.Pause();host.Panic(); } catch { }
        try { host.Dispose(); } catch { }
        LeavePlaybackLatency();
        Cocoa.KeepResponsive(false);
        if(!Dispatcher.UIThread.CheckAccess())return;
        try { StopStage(); } catch { }
        {ticker.Stop();saveTimer.Stop();}
    }

    TextBlock? pressureLabel;
    void PaintPressure()
    {
        if(pressureLabel==null)return;
        long late=host.Armed?host.Dropouts:0;
        if(late>0){
            pressureLabel.Text=late==1?"1 late buffer":$"{late} late buffers";
            pressureLabel.IsVisible=true;
        }else pressureLabel.IsVisible=false;
    }

    bool CheckAudioFault()
    {
        if(shutdown || !booted || panic)return false;
        var fault=host.Fault;
        if(fault!=null && engineFault!=fault || armReviewed.Count>0 && !host.Armed)
        {
            engineFault=fault;
            EmergencyStop(fault??"The reviewed endpoint closed. Check the physical patch and review outputs again.");
            return true;
        }
        return false;
    }
    void Tick()
    {
        if(shutdown||!booted||CheckAudioFault())return;
        if(!mix.Playing){
            if(!busy && host.Discarding)host.Panic();
            LeavePlaybackLatency();
        }
        Cocoa.KeepResponsive(mix.Playing);
        PaintMenus();
        PaintPressure();
        if(silentToastUntil>0 && uptime.ElapsedMilliseconds>silentToastUntil)ClearNotice();
        if(!busy && ready)UpdateStage();else paintWindow?.Invoke();
        for(int i=0;i<repaint.Count;i++)repaint[i]();
    }
    void Paint(Action paint){ repaint.Add(paint);paint(); }
    bool playPrompt;
    void ShowNotice(string message,bool warning=false,bool sticky=false,bool untilPlay=false)
    {
        playPrompt=untilPlay;
        var g=GridOf("* auto");
        g.At(Para(message.Trim(),13,warning?Caution:Blue).Space(16,7,10,7));
        g.At(IconButton("close","Dismiss",ClearNotice,30,Soft,15).Space(0,0,12,0),1);
        notice.Background=warning?AmberBack:Picked;
        notice.Child=g;notice.IsVisible=true;
        silentToastUntil=sticky?0:uptime.ElapsedMilliseconds+(warning?9500:4500);
    }
    void ClearNotice(){playPrompt=false;notice.Child=null;notice.IsVisible=false;silentToastUntil=0;}
    void Go(Page destination)
    {
        if(busy)return;
        Dismiss();
        page=destination;Draw(navigation:true);
        if(page==Page.Outputs && devices==null)RefreshDevices();
    }

    // Only the active view receives input and tick updates. Retain this song’s
    // operating views, including output meters during a reviewed session.
    // Any edit, new song, arm, fault or layout change invalidates the views.
    sealed record SavedPane(Grid Body, Action[] Updates, Action[] Strips);
    readonly Dictionary<Page,SavedPane> panes=[];
    Control? retainedList,temporaryPage;
    Action[]? transportTicks;
    bool viewsDirty;

    static void SetVisible(Control pane,bool visible)
    {
        // A collapsed Avalonia control keeps its bounds and scroll position, and takes no input.
        if(pane.IsVisible==visible)return;
        if(!visible && pane.IsKeyboardFocusWithin)TopLevel.GetTopLevel(pane)?.FocusManager?.Focus(null);
        if(!visible)foreach(var meter in pane.GetVisualDescendants().OfType<Meter>())meter.Clear();
        pane.IsVisible=visible;
    }
    void AttachTransport()
    {
        if(transportTicks!=null)
        {
            foreach(var tick in transportTicks)Paint(tick);
            return;
        }
        int first=repaint.Count;
        DrawTransport();
        transportTicks=repaint.Skip(first).ToArray();
    }

    void Draw(bool navigation=false)
    {
        if(!booted||closing)return;
        bool valid=ready && !busy && !panic && song!=null;
        bool rebuild=!navigation || !valid || viewsDirty;
        if(rebuild){
            panes.Clear();retainedList=null;transportTicks=null;
            workspace.Children.Clear();viewsDirty=false;
        }
        else if(temporaryPage!=null)workspace.Children.Remove(temporaryPage);
        temporaryPage=null;
        repaint.Clear();updateStrips.Clear();
        if(rebuild)DrawRail();else foreach(var highlight in railSelection)highlight();
        if(rebuild || stageSharing)DrawTitle();
        bool songPage=page is Page.Tracks or Page.Mixer or Page.Arrange or Page.Stage;
        bool list=showList && songPage;
        if(list && retainedList==null)retainedList=workspace.At(SetList().Size(narrow?213:wide?264:242));
        if(retainedList!=null)SetVisible(retainedList,list);
        bool remember=valid && (songPage || page==Page.Outputs && host.Armed);
        foreach(var pair in panes)SetVisible(pair.Value.Body,pair.Key==page);
        if(remember && panes.TryGetValue(page,out var saved))
        {
            updateStrips.AddRange(saved.Strips);
            foreach(var update in updateStrips)update();
            foreach(var tick in saved.Updates)Paint(tick);
            AttachTransport();
            return;
        }
        var body=GridOf("*","auto *");
        // Full-width pages span the hidden set column. Changing pages must
        // not resize the other panes and reconstruct every waveform.
        workspace.At(body.Space(list?16:narrow?22:35,8,narrow?22:34,12),list?1:0,0,list?1:2);
        if(busy) {
            activityLabel=Label(activity,21,Text,true).Space(0,8);
            var details=Stack(activityLabel);
            if(transfer!=null){
                transferBar=new Border { Height=4, Background=Blue, HorizontalAlignment=HorizontalAlignment.Left };
                transferText=Label("",14,Soft);
                details.AddItem(new Border { Width=360,Height=4,Child=transferBar,Background=Edge }.Space(0,10,0,12));
                details.AddItem(transferText);
                ShowTransfer();
            }else details.AddItem(Para("Playback is stopped.",14).Space(0,6));
            if(cancel!=null)details.AddItem(ActionButton("Cancel",()=>cancel?.Cancel(),outline:true).Space(0,14).Align(HorizontalAlignment.Left));
            body.At(details.Align(HorizontalAlignment.Center),0,1);
        } else if(page is Page.Tracks or Page.Mixer or Page.Arrange or Page.Stage) {
            if(song==null)body.At(Empty("Your set is empty","Add a song to import audio or rehearse with a click.","Add song",NewSong),0,1);
            else {
                body.At(SongHeader(song));
                var pane=page switch{Page.Mixer=>MixerView(song),Page.Arrange=>ArrangeView(song),Page.Stage=>StageView(song),_=>TracksView(song)};
                body.At(pane,0,1);
            }
        } else {
            body.At(page switch {Page.Outputs=>OutputView(),Page.Sets=>SetsView(),_=>HelpView()},0,0,1,2);
        }
        if(remember)panes[page]=new SavedPane(body,repaint.ToArray(),updateStrips.ToArray());
        else temporaryPage=body;
        AttachTransport();
    }
    static Control Empty(string title,string detail,string action,Action click)
    {
        var g=Stack(Label(title,25,Text,true),Para(detail,15).Space(0,7,0,20),ActionButton(action,click,"add",true).Align(HorizontalAlignment.Left));
        return g.Align(HorizontalAlignment.Center).Size(390);
    }
}

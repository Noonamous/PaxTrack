using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Shell;
using System.Windows.Threading;
using Microsoft.Win32;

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
    readonly Grid shell=GridOf("auto *","44 auto * auto");
    readonly Grid workspace=GridOf("auto *");
    readonly Grid rail=GridOf();
    readonly Grid titlebar=GridOf();
    readonly Border notice=new(){Visibility=Visibility.Collapsed};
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
        Icon=new BitmapImage(new Uri("pack://application:,,,/Brand/Dove.ico"));
        MinWidth=800;MinHeight=480;
        Width=Math.Min(1560,SystemParameters.WorkArea.Width*.94);
        Height=Math.Min(970,SystemParameters.WorkArea.Height*.92);
        WindowStartupLocation=WindowStartupLocation.CenterScreen;
        WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.CanResize;
        UseLayoutRounding=true;SnapsToDevicePixels=true;
        TextOptions.SetTextFormattingMode(this,TextFormattingMode.Display);
        WindowChrome.SetWindowChrome(this,new WindowChrome {
            CaptionHeight=0, ResizeBorderThickness=new Thickness(6),GlassFrameThickness=Zero,CornerRadius=new CornerRadius(0),
            UseAeroCaptionButtons=false});
        if(App.Testing)
        {
            WindowStartupLocation=WindowStartupLocation.Manual;
            Left=-25000;Top=-24000;ShowInTaskbar=false;ShowActivated=false;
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
        Content=screen;
        overlay.Visibility=Visibility.Collapsed;
        rail.Background=Rail;
        titlebar.Background=Ground;
        titlebar.MouseLeftButtonDown+=(_,e)=>{
            if(e.Handled)return;
            if(e.ClickCount==2)MaximizeOrRestore();
            else if(e.LeftButton==MouseButtonState.Pressed && !App.Testing)DragMove();
        };
        SourceInitialized+=(_,_)=>ObserveWindowsSession();
        StateChanged+=(_,_)=>{
            shell.Margin=WindowState==WindowState.Maximized?new Thickness(SystemParameters.WindowResizeBorderThickness.Left+4):Zero;
            if(booted)DrawTitle();
        };
        SizeChanged+=(_,_)=>Adapt();
        Loaded+=async (_,_)=>await StartDesk();
        PreviewKeyDown+=HandleKeys;
        Closing+=CloseDesk;
        Closed+=(_,_)=>ShutdownAudio();
        AllowDrop=!App.Testing;
        PreviewDragOver+=(_,e)=>{
            e.Effects=e.Data.GetDataPresent(DataFormats.FileDrop) && !busy && !HasOverlay && !host.Armed && !mix.Playing && song!=null ?
                DragDropEffects.Copy:DragDropEffects.None;e.Handled=true;
        };
        Drop+=(_,e)=>{
            if(!busy && !HasOverlay && !host.Armed && !mix.Playing && song!=null && e.Data.GetData(DataFormats.FileDrop) is string[] paths)
                ConfirmImport(paths);
            e.Handled=true;
        };
        saveTimer.Tick+=(_,_)=>Save();
        ticker.Tick+=(_,_)=>Tick();
    }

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
            if(!App.Testing)MessageBox.Show(this,ex.Message,"PaxTrack could not open",MessageBoxButton.OK,MessageBoxImage.Error);
            Application.Current.Shutdown(15);
        }
    }

    double contentScale=1;
    void Adapt(bool draw=true)
    {
        // At high desktop scaling some laptop work areas are under 600 logical pixels tall.
        double fit=Math.Min(1,Math.Min(ActualWidth/960d,ActualHeight/600d));
        if(fit>0 && Math.Abs(contentScale-fit)>.0001){
            contentScale=fit;
            screen.LayoutTransform=fit==1?Transform.Identity:new ScaleTransform(fit,fit);
        }
        bool nextMini=ActualWidth<1130, nextNarrow=ActualWidth<1300,nextShort=ActualHeight<740;
        bool nextWide=(railOverride??ActualWidth>=1670)&&ActualWidth>=1210;
        bool nextList=(listOverride??!nextMini)&&(!nextWide||ActualWidth>=1300);
        bool changed=(narrow,wide,showList,mini,shortDesk)!=(nextNarrow,nextWide,nextList,nextMini,nextShort);
        shortDesk=nextShort;
        (narrow,wide,showList,mini)=(nextNarrow,nextWide,nextList,nextMini);
        if(booted && changed && draw)Draw();
    }

    void MaximizeOrRestore()=>WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized;

    void CloseDesk(object? sender,CancelEventArgs e)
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
        try { StopStage(); } catch { }
        if(Dispatcher.CheckAccess()){ticker.Stop();saveTimer.Stop();}
    }

    TextBlock? pressureLabel;
    void PaintPressure()
    {
        if(pressureLabel==null)return;
        long late=host.Armed?host.Dropouts:0;
        if(late>0){
            pressureLabel.Text=late==1?"1 late buffer":$"{late} late buffers";
            pressureLabel.Visibility=Visibility.Visible;
        }else pressureLabel.Visibility=Visibility.Collapsed;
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
        notice.Child=g;notice.Visibility=Visibility.Visible;
        silentToastUntil=sticky?0:uptime.ElapsedMilliseconds+(warning?9500:4500);
    }
    void ClearNotice(){playPrompt=false;notice.Child=null;notice.Visibility=Visibility.Collapsed;silentToastUntil=0;}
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
    FrameworkElement? retainedList,temporaryPage;
    Action[]? transportTicks;
    bool viewsDirty;

    static void SetVisible(FrameworkElement pane,bool visible)
    {
        var target=visible?Visibility.Visible:Visibility.Hidden;
        if(pane.Visibility==target)return;
        if(!visible && pane.IsKeyboardFocusWithin)Keyboard.ClearFocus();
        pane.Visibility=target;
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
    static FrameworkElement Empty(string title,string detail,string action,Action click)
    {
        var g=Stack(Label(title,25,Text,true),Para(detail,15).Space(0,7,0,20),ActionButton(action,click,"add",true).Align(HorizontalAlignment.Left));
        return g.Align(HorizontalAlignment.Center).Size(390);
    }
}

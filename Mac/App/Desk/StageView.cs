using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Threading;
using Avalonia.Controls.Shapes;

namespace PaxTrack;

internal sealed partial class Desk
{
    StageFeed? feed;
    bool stageSharing=>feed?.Enabled==true;
    Window? stageWindow;
    Action? paintWindow;
    void StageConsent()
    {
        if(stageSharing){EndSharing();Draw();return;}
        if(!ready||busy||song==null)return;
        if(panic){ShowNotice("Reset the emergency stop before sharing.",true);return;}
        feed??=new StageFeed(files.Home);
        var info=Stack(
            Para("A local reader such as a future PaxCue adapter can read the song title, current and next sections, guide cue, timing and transport state. Check cues for private details.",15),
            Para("Only your macOS account can read the file. Each update expires after two seconds. The feed cannot start playback or control other apps.",14).Space(0,13),
            Label("Status file",13,Soft,true),Para(feed.FilePath,13,Blue).Space(0,5,0,0));
        Panel("Share cues for this set?",info,"Share locally",()=>{
            feed.Enable();UpdateStage();Draw();return true;
        });
    }
    void UpdateStage()
    {
        if(song==null)return;
        if(stageSharing)feed!.Tick(song,mix,host.Armed);
        if(feed!=null && !feed.Enabled && feed.Error!=null){
            string error=feed.Error;feed.Dispose();feed=null;
            ShowNotice("Cue sharing stopped. "+error,true,true);Draw();
        }
        paintWindow?.Invoke();
    }
    void EndSharing()
    {
        if(feed!=null){
            feed.Disable();
            if(feed.Error!=null && !shutdown)ShowNotice(feed.Error,true,true);
            feed.Dispose();feed=null;
        }
    }
    void StopStage()
    {
        EndSharing();
        stageWindow?.Close();
        paintWindow=null;
    }

    Control StageView(Song s)
    {
        if(!ready)return Empty("Check this song",loadProblem??"Reload the audio before showing cues.","Tracks",()=>Go(Page.Tracks));
        var pane=GridOf("*","* auto");
        var view=ConfidenceView(out var refresh,false);
        pane.At(view);Paint(refresh);
        var footer=pane.At(GridOf("* auto"),0,1);
        var text=stageSharing?"Local cue feed on":"Cue sharing off";
        var status=footer.At(Label(text,13,stageSharing?Blue:Soft).Space(0,0,16,0));
        if(stageSharing)status.ToolTip=feed!.FilePath;
        footer.At(ActionButton(stageWindow==null?"Open stage window":"Close stage window",ToggleStageWindow,"expand",color:Soft,size:13,height:34),1);
        return pane;
    }
    void ToggleStageWindow()
    {
        if(stageWindow!=null){stageWindow.Close();return;}
        if(!ready||panic||busy)return;
        var screenView=ConfidenceView(out var refresh,true);
        // Not a child of the desk. macOS moves child windows with their parent and keeps them on its display.
        var win=new Window{
            Title="PaxTrack stage",Background=Ground,Foreground=Text,FontFamily=Face,
            Width=980,Height=610,MinWidth=620,MinHeight=420,WindowStartupLocation=WindowStartupLocation.Manual,
            Position=new PixelPoint(Position.X+(int)((ActualWidth-980)/2*DesktopScaling),Position.Y+(int)((ActualHeight-610)/2*DesktopScaling)),
            Content=screenView,UseLayoutRounding=true
        };
        if(App.Testing){win.Position=new PixelPoint(-22000,-22000);win.ShowActivated=false;win.ShowInTaskbar=false;}
        win.AddHandler(KeyDownEvent,(_,e)=>{
            if(e.Key==Key.Escape){EmergencyStop();e.Handled=true;}
            if(e.Key==Key.F11 || e.Key==Key.F && e.KeyModifiers==(Command|KeyModifiers.Control)){ToggleFullScreen(win);e.Handled=true;}
        },RoutingStrategies.Tunnel);
        AttachMenus(win);
        stageWindow=win;paintWindow=refresh;
        win.Closed+=(_,_)=>{stageWindow=null;paintWindow=null;viewsDirty=true;if(!shutdown && !closing && page==Page.Stage)Draw();};
        win.Show();refresh();Draw();
    }

    static void ToggleFullScreen(Window win)=>win.WindowState=win.WindowState==WindowState.FullScreen?WindowState.Normal:WindowState.FullScreen;

    Control ConfidenceView(out Action refresh,bool detached)
    {
        var root=GridOf("*","auto * auto");
        var top=root.At(GridOf("* auto"));
        var title=top.At(Label("",detached?24:16,Soft,true));
        var clock=top.At(Label("",detached?28:21,Text,true).Space(12,0,0,0),1);
        var core=root.At(GridOf("*","1.25* .9*"),0,1);
        var center=core.At(Label("",74,Text,true).Align(HorizontalAlignment.Left,VerticalAlignment.Bottom));
        var cue=core.At(Para("",26,Blue).Align(HorizontalAlignment.Stretch,VerticalAlignment.Top).Space(0,14,0,10),0,1);
        var bottom=root.At(GridOf("* auto","auto auto"),0,2);
        bottom.At(Rule().Space(0,0,0,19),0,0,2);
        var next=bottom.At(Label("",23,Soft,true),0,1);
        var beats=bottom.At(Row().Space(14,0,0,0),1,1);
        string? previous=null;
        int previousBeat=-1;
        root.SizeChanged+=(_,_)=>{
            double fontsize=Math.Clamp(Math.Min(root.ActualWidth*.105,root.ActualHeight*.20),32,124);
            center.FontSize=fontsize;
            cue.FontSize=Math.Clamp(fontsize*.39,17,41);
            cue.LineHeight=cue.FontSize*1.33;
        };
        refresh=()=>{
            if(!ready||busy||song==null||panic){
                title.Text=clock.Text=next.Text=cue.Text="";center.Text=panic?"Stopped":"Stand by";
                beats.Children.Clear();previous=null;return;
            }
            var state=mix.StageStatus(song,host.Armed);
            bool waiting=state.Transport=="stationary";
            var lead=state.CountRemaining>0;
            title.Text=detached?state.Song:state.Transport switch {
                "ended"=>"End of song","stationary"=>"Ready","countIn"=>"Count-in",_=>state.SectionLoop?"Looping":state.Pass>1?$"Pass {state.Pass} of {state.Passes}":"Now"
            };
            var section=RunOrder.At(song,state.SourceFrame);
            var end=state.RangeEndFrame.HasValue?Math.Min(state.RangeEndFrame.Value,RunOrder.End(song,section)):RunOrder.End(song,section);
            clock.Text=lead?$"{state.CountRemaining}":TimeText(state.Transport=="ended"?0:Math.Max(0,end-state.SourceFrame),state.Tempo,true);
            center.Text=lead?"Count-in":state.Section;
            cue.Text=state.Cue;
            next.Text=(state.QueuedStep!=null?"Queued    ":"Next    ")+(state.NextSection??"End of song");
            if(previous!=song.Id||beats.Children.Count!=state.BeatsPerBar){
                previous=song.Id;previousBeat=-1;
                beats.Children.Clear();
                for(int i=0;i<state.BeatsPerBar;i++){
                    double diameter=state.BeatsPerBar>8?10:16;
                    beats.AddItem(new Ellipse{Width=diameter,Height=diameter,Fill=Edge}.Space(4,0));
                }
            }
            int active=waiting||state.Transport=="ended"?0:state.Beat;
            if(previousBeat!=active){
                previousBeat=active;
                for(int i=0;i<beats.Children.Count;i++)((Ellipse)beats.Children[i]).Fill=active==i+1?Blue:Edge;
            }
        };
        return Box(root,detached?Ground:Surface,detached?0:20,detached?42:narrow?22:34).Space(0,4,0,11);
    }
}

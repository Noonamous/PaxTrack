using System.Diagnostics;
using System.Windows.Threading;

namespace PaxTrack;

internal sealed partial class Desk
{
    // Move between all five operating views while a single long item plays.
    // Report aggregate changes after playback so that file I/O stays off the clock.
    async Task ViewPass()
    {
        const int rounds=12;
        Page[] pages=[Page.Tracks,Page.Mixer,Page.Arrange,Page.Stage,Page.Outputs];
        var times=new double[pages.Length,rounds];
        var deltas=new long[pages.Length,rounds];
        var ui=new long[pages.Length,rounds];
        var sinks=inspector!;
        Go(Page.Tracks);
        Play();
        await Until(()=>mix.Playing && sinks.NonSilent>2,"Mixer active during screen changes");
        foreach(var p in pages){Go(p);await Idle(200);}
        var baseline=(Bytes:GC.GetTotalAllocatedBytes(true),Pause:GC.GetTotalPauseDuration(),
            Gen0:GC.CollectionCount(0),Gen1:GC.CollectionCount(1),Gen2:GC.CollectionCount(2),Late:host.Dropouts);
        long begin=Stopwatch.GetTimestamp();
        for(int i=0;i<rounds;i++)
        {
            for(int j=0;j<pages.Length;j++){
                long initial=GC.GetTotalAllocatedBytes(false);
                long local=GC.GetAllocatedBytesForCurrentThread();
                long start=Stopwatch.GetTimestamp();
                Go(pages[j]);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                screen.UpdateLayout();
                times[j,i]=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                ui[j,i]=GC.GetAllocatedBytesForCurrentThread()-local;
                await Task.Delay(270);
                deltas[j,i]=GC.GetTotalAllocatedBytes(false)-initial;
                if(page!=pages[j]||!host.Armed||!mix.Playing||panic||host.Fault!=null)throw new InvalidOperationException("Navigation interrupted playback.");
            }
        }
        var elapsed=Stopwatch.GetElapsedTime(begin);
        var pause=GC.GetTotalPauseDuration()-baseline.Pause;
        long allocated=GC.GetTotalAllocatedBytes(true)-baseline.Bytes;
        int gen0=GC.CollectionCount(0)-baseline.Gen0,gen1=GC.CollectionCount(1)-baseline.Gen1,gen2=GC.CollectionCount(2)-baseline.Gen2;
        long late=host.Dropouts-baseline.Late;
        var playing=mix.Playing;
        Check(playing && mix.Clipped==0 && mix.InvalidBuffers==0 && sinks.Errors==0 && sinks.ActiveChannels==255,
              "Sixty screen changes while playing 24 lanes without clipped or invalid data");
        Log($"Elapsed {elapsed.TotalSeconds:F3} s   Total managed allocation {allocated} B   GC pause {pause.TotalMilliseconds:F3} ms   collections {gen0}/{gen1}/{gen2}   Late buffers {late}");
        for(int j=0;j<pages.Length;j++){
            long all=0,turn=0;double took=0,peak=0;
            for(int i=0;i<rounds;i++){all+=deltas[j,i];turn+=ui[j,i];took+=times[j,i];peak=Math.Max(peak,times[j,i]);}
            Log($"{pages[j],-9} {rounds} visits   Mean managed bytes per visit {all/rounds}   UI through first idle {turn/rounds} B   Mean switch {took/rounds:F3} ms   Peak {peak:F3} ms");
        }
        Log("All-process allocation includes the 270 ms settling time after each view. Per-visit totals are estimates. The UI count stops at first dispatcher idle.");
        await ViewStateChecks();
        timing!.Report(Log);
        Log("VERIFIED");
    }

    async Task ViewStateChecks()
    {
        Check(panes.Count==5 && paneCount()==1 && panes[Page.Outputs].Body.IsVisible,
            "Exactly one of five operating views is visible");
        var retained=panes[Page.Mixer];
        var oldSong=song!;
        var hiddenMute=Descendants<System.Windows.Controls.Button>(retained.Body).Single(b=>
            System.Windows.Automation.AutomationProperties.GetName(b)=="Mute Signal 3");
        var hiddenLevel=Descendants<System.Windows.Controls.Slider>(retained.Body).Single(s=>
            System.Windows.Automation.AutomationProperties.GetName(s)=="Signal 3 level");
        hiddenMute.RaiseEvent(new System.Windows.RoutedEventArgs(System.Windows.Controls.Button.ClickEvent,hiddenMute));
        hiddenLevel.Value=-9;
        Check(!oldSong.Stems[2].Mute && oldSong.Stems[2].Db==-24 && hiddenLevel.Value==-24 && !viewsDirty,
            "A hidden button or fader cannot alter the mix");
        Go(Page.Mixer);await Idle();
        Check(paneCount()==1 && retained.Body.IsVisible && !panes[Page.Outputs].Body.IsVisible &&
            ReferenceEquals(retained,panes[Page.Mixer]),"The mixer reopens with the same controls for this song");
        var row=Descendants<System.Windows.Controls.ScrollViewer>(retained.Body)
            .First(t=>t.IsVisible&&t.ScrollableWidth>250);
        row.ScrollToHorizontalOffset(210);await Idle();
        var horizontal=row.HorizontalOffset;
        Go(Page.Tracks);await Idle();
        var tracks=panes[Page.Tracks];
        var list=Descendants<System.Windows.Controls.ScrollViewer>(tracks.Body).First(t=>t.IsVisible&&t.ScrollableHeight>250);
        list.ScrollToVerticalOffset(156);await Idle();
        var vertical=list.VerticalOffset;
        Go(Page.Mixer);await Idle();
        Check(horizontal>190 && Math.Abs(row.HorizontalOffset-horizontal)<1,"Horizontal mixer position is retained");
        Go(Page.Tracks);await Idle();
        Check(vertical>130 && Math.Abs(list.VerticalOffset-vertical)<1,"Vertical lane position is retained");
        Go(Page.Mixer);await Idle();
        var slider=VisibleSlider("Signal 3 level");slider.Value=-19.5;
        Press("Mute Signal 3");Press("Solo Signal 4");
        Check(oldSong.Stems[2].Mute && oldSong.Stems[3].Solo && Math.Abs(oldSong.Stems[2].Db+19.5)<.001,
            "Mute, solo and fader still operate on the current mix");
        Go(Page.Tracks);await Idle();
        Check(panes.Count==1 && !ReferenceEquals(tracks,panes[Page.Tracks]) &&
            Math.Abs(VisibleSlider("Signal 3 level").Value+19.5)<.001,
            "A mix edit invalidates the old controls and appears in Tracks");
        Go(Page.Outputs);await Idle();
        Check(host.Armed && mix.Playing && paneCount()==1 && panes[Page.Outputs].Body.IsVisible,
            "View changes preserve only the reviewed memory endpoint");
        Press("Disarm output");await Idle();
        Check(panes.Count==0 && !host.Running && !host.Armed && !mix.Playing && !panic,
            "Disarm drops every retained pane and retires the clock");
        Go(Page.Tracks);await Idle();
        var old=panes[Page.Tracks];
        await LoadSong(set.Songs[1]);await Idle();
        Check(song==set.Songs[1] && panes.Count==1 && !ReferenceEquals(old,panes[Page.Tracks]) &&
            !old.Body.IsVisible && !mix.Playing && !host.Armed &&
            Math.Abs(VisibleSlider("Signal 3 level").Value+24)<.001,
            "Switching songs cannot retain a stale fader or restart output");
        Go(Page.Stage);await Idle();
        Press("Open stage window");await Idle();
        Go(Page.Mixer);await Idle();
        stageWindow!.Close();await Idle();
        Go(Page.Stage);await Idle();
        Check(stageWindow==null && Descendants<System.Windows.Controls.Button>(screen).Any(x=>
            x.IsVisible && System.Windows.Automation.AutomationProperties.GetName(x)=="Open stage window"),
            "External display close refreshes the saved Stage view");
        Go(Page.Mixer);await Idle();
        var prior=panes[Page.Mixer];
        Width=980;Height=620;await Idle();
        Check(!ReferenceEquals(prior,panes[Page.Mixer]) && paneCount()==1,
            "A compact layout rebuilds the active controls");
        Go(Page.Tracks);await Idle();
        Press("Panic");await Idle();
        Check(panic && panes.Count==0 && !host.Armed && !host.Running && !stageSharing,
            "Panic invalidates cached screens and leaves the station stopped");
        int paneCount()=>panes.Values.Count(view=>view.Body.IsVisible);
        System.Windows.Controls.Slider VisibleSlider(string name)=>Descendants<System.Windows.Controls.Slider>(screen)
            .Single(t=>t.IsVisible && System.Windows.Automation.AutomationProperties.GetName(t)==name);
    }
}

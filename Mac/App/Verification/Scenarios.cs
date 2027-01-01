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

namespace PaxTrack;

internal sealed partial class Desk
{
    async Task OpenFixture()
    {
        var test=library.List().FirstOrDefault(s=>s.Name=="Sunday rehearsal"&&s.Error==null&&s.SongCount==4);
        var fixture=test==null?Soundcheck.Create(library):library.Open(test.Id);
        fixture.SelectedSongId=fixture.Songs[0].Id;
        await SwitchSet(fixture);
        ClearNotice();Draw();
        await Idle();
        Check(song?.Title=="Channel check" && ready && audio.Count==6 && waves.All(w=>w.High>0),"Six real test lanes loaded with measured waveforms");
    }
    async Task DeskPass()
    {
        await OpenFixture();
        var markerFixture=new Song { Frames=512*256, Sections=Enumerable.Range(0,512).Select(i=>new Section {Start=i*256}).ToList() };
        bool aligned=RunOrder.At(markerFixture,-1)==markerFixture.Sections[0] && RunOrder.At(markerFixture,markerFixture.Frames)==markerFixture.Sections[^1];
        long allocations=GC.GetAllocatedBytesForCurrentThread();
        for(int i=0;i<512;i++){
            var section=markerFixture.Sections[i];
            aligned&=RunOrder.At(markerFixture,section.Start)==section && RunOrder.At(markerFixture,section.Start+255)==section &&
                      RunOrder.End(markerFixture,section)==section.Start+256;
        }
        long markerBytes=GC.GetAllocatedBytesForCurrentThread()-allocations;
        Check(aligned && markerBytes==0,"All 512 marker starts, interior frames and ends resolve exactly without lookup allocations");
        var original=song!;
        await Capture("01-Tracks");
        Check(Descendants<Button>(screen).Where(b=>b.IsShown && b is not RepeatButton).All(b=>!string.IsNullOrWhiteSpace(AutomationProperties.GetName(b))),"Named buttons on the tracks desk");
        var gcBefore=System.Runtime.GCSettings.LatencyMode;
        Press("Play");
        await Until(()=>mix.Position>Clock.Frames(.2),"Silent transport advances on audio clock");
        Check(host.Discarding && !host.Armed && host.Device==null,"Discard rehearsal opens no device");
        Log($"Silent clock real-time scheduling active   {host.MultimediaScheduling}");
        Seek(Clock.Frames(13.2)); await Idle(115);
        Check(mix.Playing && mix.Position>=Clock.Frames(13.2) && mix.Position<Clock.Frames(14.5),"Seek while playing");
        Press("Pause");var frozen=mix.Position;await Idle(85);
        Check(!mix.Playing&&frozen==mix.Position,"Pause holds exact source frame");
        Check(!host.Running && !host.MultimediaScheduling && !panic,"Pause releases the discard clock and its scheduling task");
        Check(gcBefore==System.Runtime.GCSettings.LatencyMode,"Pause restores the initial runtime memory policy");
        Press("Loop this section   L");Check(mix.Loop,"Section hold enabled through transport");
        Press("Loop this section   L");
        SetLoopRange(Clock.Frames(12),Clock.Frames(12.12));Play();
        await Until(()=>mix.LoopCount>=3,"Range wraps at least three times");
        Stop();Check(!host.Running && !host.MultimediaScheduling && !panic,"Stop releases the resumed discard clock");
        Range();Check(mix.RangeEnd==0,"Clear A–B range");Seek(Clock.Frames(16));
        Press("Mixer");await Idle();
        Press("Mute Reference");Press("Solo Pulse train");
        Check(original.Stems[0].Mute && original.Stems[1].Solo,"Mute and solo affect the song");
        Play();await Idle(125);
        await Capture("02-Mixer");
        Stop();Press("Mute Reference");Press("Clear solos");
        Check(original.Stems.All(s=>!s.Mute&&!s.Solo),"Mute release and solo clear");
        Press("Arrange");await Idle();
        await PrepareAll();
        Check(prepared?.Data.Count==6,"Prepare four songs with six shared renditions");
        ClearNotice();
        var switchTimer=Stopwatch.StartNew();
        Press("Section jumps");await Until(()=>!busy&&song?.Title=="Section jumps","Switch songs without auto-play");
        Log($"Prepared song selection and desk reconstruction   {switchTimer.Elapsed.TotalMilliseconds:F2} ms");
        Check(prepared!=null && ReferenceEquals(audio[0],prepared.Data[RenderKey.Of(song!.Stems[0],song)].Samples),"Quick switch reused verified immutable samples");
        Check(!mix.Playing && song!.Arrangement.Count==3,"Custom three-step arrangement is loaded");
        Play();Seek(Clock.Frames(15));SectionJump(song!.Sections[2]);
        Check(mix.Position<Clock.Frames(16)&&mix.Queued==-1,"Omitted section cannot cause an unrequested immediate jump during playback");
        ClearNotice();Jump(2);
        Check(mix.Queued==2,"Quantized jump queues later section");
        await Capture("03-Arrange");
        Jump(2);Check(mix.Queued<0,"Second selection cancels queued jump");
        Stop();
        Press("Stage");await Idle();Seek(Clock.Frames(27));Play();
        await Capture("04-Stage");
        Check(Descendants<TextBlock>(transport).Any(x=>AutomationProperties.GetName(x)=="Following section"&&x.Text!.Contains("Return")),"Stage and transport predict the same boundary after an omitted step");
        Press("Open stage window");await Idle();
        Check(stageWindow!=null && stageWindow.IsVisible,"Operator opened the separate confidence window");
        await Capture("12-StageWindow",target:(Control)stageWindow!.Content!);
        Press("Share cues");
        Check(!stageSharing && HasOverlay,"Stage consent precedes sharing");
        Press("Share locally");
        await Until(()=>stageSharing && File.Exists(feed!.FilePath),"Local stage file appears after consent");
        var statusPath=feed!.FilePath;
        Press("Stop sharing");
        Check(!stageSharing&&!File.Exists(statusPath),"Stage file revoked on withdrawal");
        Check(stageWindow!=null,"Withdrawing file sharing preserves the local stage window");
        Press("Close stage window");await Idle();
        Stop();
        Press("Tracks");await Idle();
        Press("Channel check");await Until(()=>!busy&&ready,"Return to main soundcheck");
        Seek(Clock.Frames(30));
        await Capture("05-Laptop",1280,720);
        await Capture("06-Compact",980,620);
        await Capture("07-Wide",1820,1024);
        Width=1440;Height=900;await Idle();
        Press("Outputs");await Idle();
        Check(devices?.Count==2 && selectedDevice==null,"No endpoint selected automatically");
        Press("Eight-channel test sink");
        await Capture("08-Outputs");
        await ReviewOutputs();
        Check(HasOverlay&&!host.Armed,"Preflight complete with explicit confirmation pending");
        await Capture("09-Review");
        Press("Arm output");await Until(()=>!busy&&host.Armed,"Explicit arm accepted by the virtual endpoint only");
        await Idle(120);
        Check(!mix.Playing&&inspector is {Packets:>0,NonSilent:0},"Arm opens silence and does not play");
        Press("Play");await Until(()=>inspector!.NonSilent>3,"Authorized virtual output contains test samples");
        await Idle();
        Check(!playPrompt && !Descendants<TextBlock>(screen).Any(b=>b.IsShown&&b.Text!.Contains("Press Play to start.")),"Play clears the arm prompt without hiding other warnings");
        var schedulingText=host.MultimediaScheduling?"Real-time":"Standard scheduling";
        Check(Descendants<TextBlock>(screen).Any(b=>b.IsShown&&b.Text!.Contains(schedulingText)),"Outputs shows the active scheduling policy");
        Check(Descendants<TextBlock>(screen).Any(b=>b.IsShown&&b.Text!.StartsWith("Late buffers")&&b.ToolTip is string tip&&tip.Contains("Render over budget")),"Late buffer detail separates scheduling and fill delays");
        await Capture("21-Timing");
        var armed=inspector!;
        Press("Panic");var packets=armed.Packets;await Idle(120);
        Check(panic&&!host.Armed&&!mix.Playing&&armed.Packets==packets&&armed.Errors==0,"Panic revokes all packets and latches");
        Check(gcBefore==System.Runtime.GCSettings.LatencyMode,"Panic restores the initial runtime memory policy");
        Play();Check(!mix.Playing,"Panic blocks restart");
        Press("Reset to silent");Check(!panic&&!host.Armed&&selectedDevice==null,"Reset requires another explicit device choice");
        Check(Cocoa.Interruptions.Length==4&&Cocoa.Interruptions.Contains("NSWorkspaceWillSleepNotification")&&Cocoa.ScreenLocked=="com.apple.screenIsLocked","Sleep, wake, user switch, power-off and lock notices are listed");
        Play();await Idle();SuspendRehearsal();
        Check(panic&&!mix.Playing&&!host.Running,"Simulated Mac session interruption latches the stop");
        ResetPanic();
        Seek(song!.Frames-Clock.Frames(.08));Play();
        await Until(()=>mix.Ended&&!host.Running&&!host.MultimediaScheduling,"Natural end releases the silent timer and its scheduling task");
        Stop();
        Go(Page.Sets);await Capture("10-Sets");
        var search=Descendants<TextBox>(screen).Single(b=>AutomationProperties.GetName(b)=="Find a set");
        search.Text="Sunday";await Idle();VerifyFields(screen,"Set filter");search.Clear();
        await Workflow();
        await OpenFixture();
        Check(Save(),"Final clean save");
    }

    async Task Workflow()
    {
        string unique=Guid.NewGuid().ToString("N")[..8];
        string work=Path.Combine(App.Scratch,"Workflow-"+unique);
        Directory.CreateDirectory(work);
        var data=set;
        var media=song!.Stems.Take(3).Select((s,i)=>{
            string path=Path.Combine(work,new[]{"Room.wav","Drums.wav","Guide.wav"}[i]);
            File.Copy(Path.Combine(library.Root,data.Id,s.File),path);return path;
        }).ToArray();
        Press("New set");await Idle();
        Descendants<TextBox>(overlay).First().Text="Wednesday rehearsal";
        Press("Create set");await Idle();
        Check(set.Name=="Wednesday rehearsal" && song==null && prepared==null,"Create empty set and release prepared audio from the old set");
        Press("Add song");await Idle();
        var inputs=Descendants<TextBox>(overlay).ToArray();
        inputs[0].Text="Rehearsal item";
        Press("Add song");await Until(()=>song!=null&&!busy,"Create a song through the form");
        ConfirmImport(media);await Idle();
        Check(HasOverlay && song!.Stems.Count==0,"Local files wait for explicit import approval");
        Press("Import stems");await Until(()=>!busy && ready && song?.Stems.Count==3,"Prepare three local stems through import form");
        Check(ready && song!.Stems.Count==3 && song.Stems[1].Role=="Rhythm" && song.Stems[2].Role=="Guide" && song.Stems[2].Output==0,"Local multiselect import, guide isolated");
        await TestEditing();
        Seek(Clock.Frames(11));
        AddMarker();await Idle();
        var fields=Descendants<TextBox>(overlay).ToArray();
        fields[0].Text="Break";fields[^1].Text="Watch the leader";
        await Capture("15-Marker");VerifyFields(overlay,"Section marker");
        Press("Add marker");
        Check(song!.Sections.Count==2 && song.Sections[1].Start==Clock.Frames(11),"Add a guide cue at the playhead");
        RepeatStep(1);await Idle();
        Descendants<TextBox>(overlay).First().Text="3";Press("Set passes");
        Check(song.Arrangement[1].Repeats==3,"Three passes survive structural reload");
        CopySong(song);
        Check(set.Songs.Count==2,"Duplicate a song without copying media");
        MoveSong(song,1);Check(set.Songs[1]==song,"Reorder the set");
        string path=Path.Combine(work,"Working.paxtrack");
        var exporting=TransferBackup(path,true);
        Check(busy && cancel!=null && transferBar!=null && transferText!=null && !host.Armed && !mix.Playing,"Export shows cancellable progress with no active output");
        await exporting;
        Check(!busy && transfer==null && cancel==null && File.Exists(path),"Export commits and clears progress");
        var importing=TransferBackup(path,false);
        Check(busy && transfer!=null && cancel!=null,"Import shows cancellable progress");
        var restored=await importing ?? throw new InvalidOperationException("Backup did not reopen.");
        Check(!busy && transfer==null && cancel==null,"Import releases progress and cancellation state");
        Check(restored.Id!=set.Id && restored.Songs[1].Sections[1].Cue=="Watch the leader"&&restored.Songs[1].Arrangement[1].Repeats==3,"Portable backup import preserves the show and creates a new ID");
        var setId=set.Id;
        var before=set.Name;set.Name+=" edited";Check(Save(),"Commit changes");var previous=library.RestorePrevious(setId);
        Check(previous.Name==before,"Restore previous revision in place");
        await SwitchSet(restored);
        var chosen=song!;
        chosen.Stems[2].Output=2;
        chosen.Stems[2].Stereo=false;
        await LoadSong(chosen);
        Go(Page.Outputs);SelectDevice(VerificationOutputs[0]);await ReviewOutputs();
        Check(HasOverlay,"Output review detects music and guide collision");
        Press("Arm output");await Idle();
        Check(HasOverlay&&!host.Armed && formError?.IsVisible==true,"Shared monitor requires a second consent");
        Press("Allow shared monitor audio");
        Press("Arm output");
        await Until(()=>!busy&&host.Armed,"Shared endpoint requires and receives virtual consent");
        var other=set.Songs.Single(x=>x!=chosen);
        await LoadSong(other);
        Check(host.Armed&&!other.Click,"Reviewed song change stays stopped on the same virtual device");
        ToggleClick();
        Check(!other.Click,"Approval for one song cannot enable an unreviewed click on another song");
        // Deliver a driver fault between dispatcher ticks. Play must not replace it with a discard clock.
        inspector!.Disconnect=true;
        Check(SpinWait.SpinUntil(()=>host.Fault!=null,TimeSpan.FromSeconds(2)),"Simulated endpoint removal reaches the control thread");
        Play();
        Check(panic&&!mix.Playing&&!host.Running&&!host.Armed&&armReviewed.Count==0,"Play after endpoint loss latches the stop before the next UI tick");
        ResetPanic();
        Play();await Until(()=>mix.Playing&&host.Running,"Explicit reset allows a new discard rehearsal");
        Check(!host.Armed&&host.Fault==null,"Discard rehearsal clears the acknowledged session fault");
        Stop();Go(Page.Outputs);SelectDevice(VerificationOutputs[0]);ClearNotice();
        chosen.Stems[2].Output=8;await LoadSong(chosen);
        await ReviewOutputs();
        Check(HasOverlay&&!host.Armed && Descendants<TextBlock>(overlay).Any(t=>t.Text=="Output blocked"),"Unsupported channel makes arming unavailable");
        Dismiss();
        chosen.Stems[2].Output=0;chosen.Stems=chosen.Stems.Take(1).ToList();
        chosen.Tempo=1.15;chosen.Semitones=2;
        await LoadSong(chosen);
        Check(ready && audio[0].Frames==(int)Math.Round(chosen.Stems[0].Frames/1.15),"Launcher loads native pitch/tempo bridge with exact length");
        var invalid=RunOrder.Clone(chosen);
        invalid.Stems[0].File="Audio/"+new string('0',64)+".wav";
        set.Songs[set.Songs.IndexOf(chosen)]=invalid;
        await LoadSong(invalid,false);
        Check(!ready&&!host.Armed&&!mix.Playing&&loadProblem!=null,"Missing media locks transport and output");
        set.Songs[set.Songs.IndexOf(invalid)]=chosen;await LoadSong(chosen,false);
        Check(ready,"Recover after restoring valid media");
    }

    async Task TestEditing()
    {
        ClearNotice();
        Press("Change tempo");await Idle();
        Input("Source bpm").Text="108";Input("Tempo (%)").Text="140";
        Press("Apply changes");
        Check(HasOverlay&&formError?.IsVisible==true&&song!.Bpm!=108,"Out-of-range tempo cannot commit other song edits");
        Input("Tempo (%)").Text="100";Input("Rehearsal notes").Text="Keep the guide on a separate output.";
        Press("Apply changes");await Until(()=>!busy&&ready&&song?.Bpm==108,"Song settings round-trip");
        Press("Change tempo");await Capture("14-Settings");VerifyFields(overlay,"Song settings");Press("Cancel");
        Width=980;Height=620;await Idle();
        Press("Change tempo");await Capture("16-CompactSettings",980,620);VerifyFields(overlay,"Compact song settings");Press("Cancel");
        Width=840;Height=520;await Idle();
        Check(contentScale<1 && screen.ActualWidth>=959 && screen.ActualHeight>=599,"Low-height work area keeps the full transport and workspace");
        await Capture("17-SmallWindow",target:this);
        Width=1440;Height=900;await Idle();
        Press("Click and count-in settings");await Idle();
        Input("Click channel (0 is off)").Text="0";Input("Count-in bars").Text="1";
        Press("Apply");
        Check(HasOverlay && formError?.IsVisible==true,"Count-in requires an assigned click channel");
        Input("Count-in bars").Text="0";Press("Apply");
        Press("Toggle click   C");
        Check(song!.ClickOutput==0&&!song.Click,"A disabled channel cannot start the metronome");
        Press("Click and count-in settings");await Idle();
        Input("Click channel (0 is off)").Text="2";Press("Apply");ClearNotice();
        Press("Mixer");await Idle();
        Press("Guide routing");await Idle();
        Press("Send Mono");Press("Send to 2");
        await Capture("13-Route");
        Press("Apply route");
        Check(song.Stems[2].Output==2 && !song.Stems[2].Stereo,"Mono guide routing form sets channel 2");
        Undo();await Until(()=>!busy&&ready&&song!.Stems[2].Output==0,"Undo the routing edit");
        Undo(true);await Until(()=>!busy&&ready&&song!.Stems[2].Output==2,"Redo the routing edit");
        Press("Guide routing");Press("Send to Off");Press("Apply route");await Idle();
        var gain=Descendants<Slider>(screen).Single(f=>f.IsShown && AutomationProperties.GetName(f)=="Room level");
        gain.Value=-19.5;
        var pan=Descendants<Slider>(screen).Single(f=>f.IsShown && AutomationProperties.GetName(f)=="Room pan");
        pan.Value=-.31;
        Check(Math.Abs(song.Stems[0].Db+19.5)<1e-6 && Math.Abs(song.Stems[0].Pan+.31)<1e-6,"Fader and pan update the mix");
        Press("Tracks");await Idle();
    }
    async Task CrashPass()
    {
        await OpenFixture();
        set.Notes="Restart probe";
        song!.Stems[0].Mute=true;MixChanged();
        Check(Save(),"Durable session written for interruption test");
        Go(Page.Outputs);SelectDevice(VerificationOutputs[1]);await ReviewOutputs();
        Press("Arm output");await Until(()=>!busy&&host.Armed,"Virtual device selected before interruption");
        Play();await Until(()=>mix.Playing&&mix.Position>1000,"Discard playback in progress at interruption");
        Log("Exiting only this verification process without desk shutdown or recovery cleanup. Expected exit code 86.");
        Environment.Exit(86);
    }
    async Task RestartPass()
    {
        Check(files.Interrupted&&set.Notes=="Restart probe","Interrupted session identified");
        Check(ready&&song!.Stems[0].Mute&&mix.Position==0&&!host.Armed&&!host.Running&&!mix.Playing,"Recovered last save, mute intact, no device, no play, fresh cursor");
        await Capture("11-Recovery");
        song!.Stems[0].Mute=false;set.Notes="Soundcheck with synthetic test signals.";
        MixChanged();Check(Save(),"Restart state saved");
        Log("VERIFIED");
    }

    async Task SoakPass()
    {
        await OpenFixture();
        var current=song!;
        bool loopBefore=mix.Loop;
        SetLoopRange(Clock.Frames(10),Clock.Frames(16));Play();
        Log($"Silent clock real-time scheduling active   {host.MultimediaScheduling}");
        var timer=Stopwatch.StartNew();var begin=host.OutputFrames;
        int n=0;
        while(timer.Elapsed.TotalSeconds<120){
            await Task.Delay(500);
            if(n++%12==0) Go((Page)((n/12)%4));
            if(!mix.Playing||host.Armed||host.Fault!=null)throw new InvalidOperationException("Rehearsal clock interrupted");
        }
        var frames=host.OutputFrames-begin;
        Log($"Elapsed {timer.Elapsed.TotalSeconds:F3} s   Frames {frames}   Loops {mix.LoopCount}   Late buffers {host.Dropouts}   Mixer overruns {mix.Overruns}   Worst render {host.PeakRenderMs:F3} ms   Clipped {mix.Clipped}");
        Check(mix.LoopCount>=19 && Math.Abs(frames/48000d-timer.Elapsed.TotalSeconds)<.25 && mix.Clipped==0,"Two-minute real-time UI and discard clock");
        Stop();Range();mix.Loop=loopBefore;Log("VERIFIED");
    }
}

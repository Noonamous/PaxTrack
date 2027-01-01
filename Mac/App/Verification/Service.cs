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
    // Isolated end-to-end endurance run. The real desk and normal playback clock
    // drive an eight-channel, in-memory endpoint. Nothing here is a live macro.
    async Task ServicePass(bool quick)
    {
        await OpenFixture();
        var seed=song!;
        var sequence=new List<Song>();
        for(int i=0;i<6;i++)
        {
            var item=RunOrder.Clone(seed);
            item.Id=Guid.NewGuid().ToString("N");
            item.Title="Routing test "+(i+1);
            item.Semitones=i switch{1=>1,4=>-1,_=>0};
            item.Click=true;item.ClickOutput=8;item.ClickDb=-24;
            item.MasterDb=-12;
            item.Stems.Clear();
            for(int lane=0;lane<24;lane++)
            {
                var stem=RunOrder.Clone(seed.Stems[lane%seed.Stems.Count]);
                stem.Id=Guid.NewGuid().ToString("N");
                stem.Name="Signal "+(lane+1);
                stem.Mute=stem.Solo=false;
                stem.Output=stem.Role=="Guide"?7:(lane%6)+1;
                if(lane==6)stem.Output=5;
                if(lane==7)stem.Output=6;
                if(lane==12)stem.Output=3;
                if(lane==13)stem.Output=4;
                stem.Db=-24;
                item.Stems.Add(stem);
            }
            if(quick){item.Frames=Clock.Rate;item.Sections=[new Section{Name="Check"}];}
            item.Arrangement=item.Sections.Select(section=>new Step{SectionId=section.Id,Repeats=5}).ToList();
            sequence.Add(item);
        }
        set.Name="Endurance test";
        set.Songs=sequence;
        set.SelectedSongId=sequence[0].Id;
        await LoadSong(sequence[0]);
        Check(ready && Save(),"Synthetic set saved with six songs, 24 mono channels, independent click and guide");
        await PrepareAll();
        Check(prepared?.Data.Count>6,"Set prepared with original and two transposed test-tone variants");
        Go(Page.Outputs);SelectDevice(VerificationOutputs[1]);await ReviewOutputs();
        Press("Arm output");await Until(()=>!busy&&host.Armed,"Endurance test armed on memory endpoint");
        var endpoint=inspector!;
        await Idle(125);
        Check(endpoint.Packets>0 && endpoint.NonSilent==0,"Endpoint silent before first explicit play");
        Log($"Real-time scheduling active   {host.MultimediaScheduling}");
        if(App.VerifyMode=="--verify-views"){await ViewPass();return;}
        var originalMode=System.Runtime.GCSettings.LatencyMode;
        var whole=Stopwatch.StartNew();
        long total=0,turns=0;
        int pages=0;
        long maximumHeap=0;
        double worstChange=0;
        foreach(var current in sequence)
        {
            var change=Stopwatch.StartNew();
            await LoadSong(current);
            worstChange=Math.Max(worstChange,change.Elapsed.TotalMilliseconds);
            Check(ready && !mix.Playing && host.Armed && prepared!=null && ReferenceEquals(endpoint,inspector),
                  current.Title+" cued from prepared samples on the same silent endpoint");
            Go(Page.Tracks);
            long expected=RunOrder.Duration(current);
            var watch=Stopwatch.StartNew();
            var before=mix.RenderedFrames;
            Play();
            if(current==sequence[0])Log($"Runtime memory policy   before {originalMode}   playing {System.Runtime.GCSettings.LatencyMode}");
            int checkpoint=0,redraw=0;
            while(!mix.Ended)
            {
                await Task.Delay(quick?30:120);
                if(panic||!host.Armed||host.Fault!=null||!mix.Playing&&!mix.Ended)
                    throw new InvalidOperationException(host.Fault??"Unexpected stop during rehearsal");
                if(watch.Elapsed.TotalSeconds>expected/(double)Clock.Rate+10)
                    throw new InvalidOperationException("Unresponsive clock during rehearsal");
                int seconds=(int)watch.Elapsed.TotalSeconds;
                if(seconds>=redraw && !mix.Ended)
                {
                    Go((Page)(pages++%5));
                    redraw+=quick?1:15;
                    maximumHeap=Math.Max(maximumHeap,GC.GetTotalMemory(false));
                }
                if(seconds>=checkpoint){
                    Log($"{DateTime.UtcNow:O}   {current.Title}   {seconds}s   Step {mix.StepIndex+1}   Pass {mix.Pass}   Late {host.Dropouts}   Overruns {mix.Overruns}   Heap {GC.GetTotalMemory(false)/1048576d:F1} MiB");
                    checkpoint+=60;
                }
            }
            // Let any last render commit its counters before reading the total.
            await Idle(60);
            long actual=mix.RenderedFrames-before;
            long repeats=current.Sections.Count*4;
            long steady=endpoint.NonSilent;await Idle(75);
            Check(!mix.Playing && mix.Position==current.Frames && mix.LoopCount==repeats &&
                  steady==endpoint.NonSilent && actual==expected,
                  $"{current.Title} ended without autoplay   {actual} source frames   {mix.LoopCount} wraps   {watch.Elapsed.TotalSeconds:F3} s including settle");
            total+=actual;turns+=mix.LoopCount;
        }
        Log($"Elapsed {whole.Elapsed.TotalSeconds:F3} s   Audio {total/(double)Clock.Rate:F3} s   Frames {total}   Wraps {turns}   Pages {pages}   Packets {endpoint.Packets}   Active mask {endpoint.ActiveChannels:X2}");
        Log($"Late buffers {host.Dropouts}   Mixer overruns {mix.Overruns}   Peak render {host.PeakRenderMs:F3} ms   Clipped {mix.Clipped}   Invalid buffers {mix.InvalidBuffers}   Interrupted blocks {mix.InterruptedBlocks}   Concurrent calls {mix.ConcurrentCallbacks}");
        Log($"Late pulls {host.LatePulls}   Slow fills {host.SlowFills}   Packets with both conditions {host.LatePulls+host.SlowFills-host.Dropouts}");
        Log($"Peak sampled heap {maximumHeap/1048576d:F1} MiB   Slowest prepared cue {worstChange:F2} ms   Times exclude physical devices");
        Check(total==(quick?30L:1800L)*Clock.Rate && endpoint.ActiveChannels==255 && endpoint.Errors==0 &&
              mix.Clipped==0 && mix.InvalidBuffers==0 && mix.ConcurrentCallbacks==0,
              "All eight lanes observed, all expected frames and no invalid samples or clips");
        Disarm();long stopped=endpoint.Packets;await Idle(150);
        Check(!host.Armed && !host.Running && !host.MultimediaScheduling && stopped==endpoint.Packets,"Disarm ended the scheduled session without additional output");
        timing!.Report(Log);
        Check(originalMode==System.Runtime.GCSettings.LatencyMode,"Original process memory policy restored after playback");
        Log("VERIFIED");
    }
}

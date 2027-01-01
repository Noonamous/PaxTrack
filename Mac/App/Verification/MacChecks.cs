using Avalonia.Controls;
using Avalonia.Media;

namespace PaxTrack;

internal sealed partial class Desk
{
    /// <summary>
    /// What no other host can check: this Mac's file permissions, audio decoders, device list,
    /// scheduling and window integration. Opens no audio device and leaves user data alone.
    /// </summary>
    async Task MacPass()
    {
        Check(OperatingSystem.IsMacOS(),"Running on macOS");
        await OpenFixture();
        MacLibraries();
        MacFiles();
        MacDecoders();
        MacDevices();
        await MacClock();
        await MacWindow();
        Log("VERIFIED");
    }

    void MacLibraries()
    {
        Check(MacNative.PaxAbi()==MacNative.Abi,"Native library version matches");
        var tone=new Pcm(Enumerable.Range(0,48000).Select(i=>.2f*MathF.Sin(MathF.Tau*440*i/48000)).ToArray(),1);
        var slower=Stretch.Render(tone,.8,3,CancellationToken.None);
        Check(slower.Frames==60000 && slower.Data.All(float.IsFinite) && slower.Data.Max()>.1f,"Pitch and tempo library returns the exact length");
    }

    void MacFiles()
    {
        var parent=MacNative.PaxUser();
        var home=LocalFiles.Disk.Look(files.Home)!.Value;
        Check(home.Kind==NodeKind.Folder && home.Owner==parent,"Library folder belongs to this account");
        var volume=LocalFiles.Disk.Volume(files.Home);
        Log($"Library volume   {volume.Format}   local {volume.Local}   ownership {volume.Ownership}");
        Check(library.List().Count>0 && Save(),"Set library lists and saves");

        using var shared=new StageFeed(files.Home);
        shared.Enable();shared.Tick(song!,mix,false);
        Check(SpinWait.SpinUntil(()=>File.Exists(shared.FilePath)||shared.Error!=null,3000) && shared.Error==null,"Stage feed publishes   "+shared.Error);
        var file=LocalFiles.Disk.Look(shared.FilePath)!.Value;
        var folder=LocalFiles.Disk.Look(Path.GetDirectoryName(shared.FilePath)!)!.Value;
        Check(file.Mode==Convert.ToInt32("600",8) && folder.Mode==Convert.ToInt32("700",8) && file.Owner==parent,"Only this account can read the stage feed");
        shared.Disable();
        Check(!File.Exists(shared.FilePath),"Stage feed is removed when sharing stops");

        string link=Path.Combine(App.Scratch,"linked");
        if(!Directory.Exists(link))Directory.CreateSymbolicLink(link,files.Home);
        bool refused=false;
        try{LocalFiles.LocalPath(Path.Combine(link,"Sets"));}catch(IOException){refused=true;}
        Check(refused,"A library behind a symbolic link is refused");
    }

    void MacDecoders()
    {
        string folder=Path.Combine(App.Scratch,"Decoders");Directory.CreateDirectory(folder);
        foreach(var (name,container,codec) in new[]{("tone.m4a","m4af","aac "),("lossless.m4a","m4af","alac"),("tone.aac","adts","aac "),("tone.flac","flac","flac")})
        {
            string path=Path.Combine(folder,name);
            MacFixtures.Encode(path,container,codec);
            var pcm=WaveDecoder.Read(path);
            int crossings=0;
            for(int i=24001;i<72000 && i<pcm.Frames;i++)if(pcm.Data[(i-1)*2]<0 && pcm.Data[i*2]>=0)crossings++;
            Check(pcm.Channels==2 && pcm.Frames is >=95000 and <100000 && Math.Abs(crossings-500)<=2,$"Decodes {codec.Trim()} in {name}   {pcm.Frames} frames");
        }
    }

    void MacDevices()
    {
        // Reads properties only. Nothing is opened, and names stay out of the log.
        var found=AudioHost.Devices();
        Log($"CoreAudio outputs   {found.Count}");
        foreach(var device in found)Log($"   {device.Channels} channels   {device.Rate} Hz   speaker map {device.ChannelMask:X}");
        Check(found.All(d=>d.Channels is >=1 and <=32 && d.Rate is >=32000 and <=192000 && d.Id.Length>0 && d.Name.Length>0),"Every listed output has a usable format");
        Check(!host.Armed && host.Device==null,"Listing outputs opens none");
    }

    async Task MacClock()
    {
        Play();await Until(()=>mix.Position>0,"Silent clock runs");
        Check(host.MultimediaScheduling,"Render thread has real-time scheduling");
        await Idle(100);
        Check(Cocoa.Responsive,"App Nap is held off during playback");
        long frames=host.OutputFrames;var watch=System.Diagnostics.Stopwatch.StartNew();
        await Task.Delay(10_000);
        double drift=(host.OutputFrames-frames)/(double)Clock.Rate-watch.Elapsed.TotalSeconds;
        Log($"Ten seconds of silent rehearsal   drift {drift*1000:F2} ms   late {host.Dropouts}   peak render {host.PeakRenderMs:F3} ms");
        Check(Math.Abs(drift)<.05 && host.Fault==null,"Silent clock keeps time");
        Stop();await Idle(100);
        Check(!Cocoa.Responsive && !host.MultimediaScheduling,"Stopping releases both");
    }

    async Task MacWindow()
    {
        Check(Face.Name.Contains("Inter") && FontManager.Current.TryGetGlyphTypeface(new Typeface(Face),out var face) && face.FamilyName.Contains("Inter"),"Bundled typeface is in use");
        Check(IsExtendedIntoWindowDecorations && WindowDecorationMargin.Top<=ButtonInset+1,$"Window buttons fit above the rail   {WindowDecorationMargin.Top:F0} of {ButtonInset:F0} points");
        Check(NativeMenu.GetIsNativeMenuExported(this),"Commands appear in the menu bar");
        Log("Title bar double-click   "+Cocoa.TitleBarAction());
        Check(Cocoa.KeyRepeats()==null,"No key event outside a key press");
        Check(Cocoa.Observing,"Session notices are observed");
        foreach(string notice in Cocoa.Interruptions)
        {
            Play();await Until(()=>mix.Playing,"Rehearsal before "+notice);
            Cocoa.Rehearse(notice);
            Check(panic && !mix.Playing && !host.Running,"Stops on "+notice);
            ResetPanic();
        }
        Go(Page.Tracks);await Idle();
        await Capture("22-Mac");
    }
}

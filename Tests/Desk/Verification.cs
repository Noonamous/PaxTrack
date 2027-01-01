using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;

namespace PaxTrack;

internal sealed partial class Desk
{
    // Only this private array can supply a target in verification mode. The factory
    // has no call path to WASAPI, even if an unsupported target is injected.
    static readonly OutputDevice[] VerificationOutputs=[
        new("memory:stereo","Stereo test sink",2,48000){ChannelMask=3},
        new("memory:eight","Eight-channel test sink",8,48000){ChannelMask=0x63F}
    ];
    sealed class VerificationSink : IOutputSink
    {
        readonly DiscardSink clock;
        readonly Timing? observer;
        public OutputDevice Format{get;}
        public long Packets,NonSilent;
        public long Errors;
        public volatile bool Disconnect;
        public volatile int ActiveChannels;
        public int Capacity=>clock.Capacity;
        public double LatencyMs=>0;
        public VerificationSink(OutputDevice d,WaitHandle signal,Timing? measurement){Format=d;clock=new DiscardSink(d.Channels,signal);observer=measurement;}
        public void Start()=>clock.Start();
        public void Flush()=>clock.Flush();
        public int WaitNext(out bool starved)
        {
            long begin=Stopwatch.GetTimestamp();
            var pause=observer==null?TimeSpan.Zero:GC.GetTotalPauseDuration();
            int frames=clock.WaitNext(out starved);
            if(starved)observer?.WaitPressure(begin,pause,frames);
            if(Disconnect)throw new IOException("Simulated endpoint removed.");
            return frames;
        }
        public void Submit(float[] buffer,int frames,Func<bool> revoked)
        {
            if(revoked())return;
            bool audible=false;
            int observed=ActiveChannels;
            int index=0;
            foreach(var value in buffer.AsSpan(0,frames*Format.Channels)){
                if(!float.IsFinite(value)||Math.Abs(value)>1f)Interlocked.Increment(ref Errors);
                if(value!=0){audible=true;observed|=1<<(index%Format.Channels);}
                index++;
            }
            ActiveChannels=observed;
            if(audible)Interlocked.Increment(ref NonSilent);
            Interlocked.Increment(ref Packets);
        }
        public void Dispose()=>clock.Dispose();
    }
    VerificationSink? inspector;
    IOutputSink OpenVerificationSink(OutputDevice d,WaitHandle signal)
    {
        if(!App.Testing||!VerificationOutputs.Any(allowed=>ReferenceEquals(d,allowed)))
            throw new InvalidOperationException("Verification forbids physical output.");
        return inspector=new VerificationSink(d,signal,timing);
    }

    string VerifyLog=>Path.Combine(App.RunFolder,App.VerifyMode[2..]+".txt");
    void Check(bool condition,string detail)
    {
        Log((condition?"PASS  ":"FAIL  ")+detail);
        if(!condition)throw new InvalidOperationException("Check failed — "+detail);
    }
    void Log(string line)=>File.AppendAllText(VerifyLog,line+Environment.NewLine);
    static IEnumerable<T> Descendants<T>(DependencyObject root) where T:DependencyObject
    {
        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++){
            var child=VisualTreeHelper.GetChild(root,i);
            if(child is T found)yield return found;
            foreach(var item in Descendants<T>(child))yield return item;
        }
    }
    TextBox Input(string name)=>Descendants<TextBox>(overlay).Single(item=>AutomationProperties.GetName(item)==name);
    void Press(string name)
    {
        screen.UpdateLayout();
        var target=Descendants<Button>(HasOverlay?overlay:screen).FirstOrDefault(b=>b.IsVisible&&b.IsEnabled&&AutomationProperties.GetName(b)==name)
            ??throw new InvalidOperationException("Button unavailable — "+name);
        target.RaiseEvent(new RoutedEventArgs(Button.ClickEvent,target));
    }
    async Task Idle(int ms=75)
    {
        await Task.Delay(ms);
        await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
        screen.UpdateLayout();
    }
    async Task Until(Func<bool> done,string context,int milliseconds=20000)
    {
        var time=Stopwatch.StartNew();
        while(!done() && time.ElapsedMilliseconds<milliseconds)await Idle(35);
        Check(done(),context);
    }
    void VerifyFields(DependencyObject container,string name)
    {
        screen.UpdateLayout();
        var fields=Descendants<TextBox>(container).Where(f=>f.IsVisible&&!f.AcceptsReturn&&!string.IsNullOrEmpty(f.Text)&&!f.IsReadOnly).ToArray();
        var heights=fields.Select(f=>{
            var host=(ScrollViewer)f.Template.FindName("PART_ContentHost",f);
            var line=f.GetRectFromCharacterIndex(0);
            return (host.ViewportHeight,line,f.FontSize,f.ActualHeight);
        }).ToList();
        Check(fields.Length>0 && heights.All(v=>v.ViewportHeight>=v.FontSize*1.2 && v.line.Height>=v.FontSize && v.line.Top>=0 && v.line.Bottom<=v.ActualHeight+1),
              $"{name}   {fields.Length} populated edit fields fit their viewport   minimum {heights.Min(v=>v.ViewportHeight):F1} px");
    }
    async Task Capture(string name,int width=1440,int height=900,FrameworkElement? target=null)
    {
        if(target==null){Width=width;Height=height;}
        await Idle(125);
        Tick();
        var view=target??screen;
        view.UpdateLayout();
        int w=(int)Math.Round(view.ActualWidth),h=(int)Math.Round(view.ActualHeight);
        Check(w>0 && h>0,$"Rendered {name}   {w} × {h}");
        var bitmap=new RenderTargetBitmap(w,h,96,96,PixelFormats.Pbgra32);
        bitmap.Render(view);
        var png=new PngBitmapEncoder();png.Frames.Add(BitmapFrame.Create(bitmap));
        string path=Path.Combine(App.BaseFolder,"Evidence","Screenshots");
        Directory.CreateDirectory(path);
        using var file=File.Create(Path.Combine(path,name+".png"));png.Save(file);
        if(file.Length<8000)throw new InvalidOperationException("Unexpectedly small rendering.");
    }
    async Task VerifyDesk()
    {
        File.WriteAllText(VerifyLog,$"PaxTrack   {DateTime.UtcNow:O}   {App.VerifyMode}\n{Environment.ProcessPath}\n{Environment.Version}   Windows {Environment.OSVersion.Version}   x64 {Environment.Is64BitProcess}\nDiscard and isolated memory sinks only. No audio clients or performance materials.\n");
        await Idle();
        Check(!host.Armed&&!mix.Playing&&!stageSharing,"Startup disarmed, stopped and private");
        if(App.VerifyMode=="--verify-crash"){await CrashPass();return;}
        if(App.VerifyMode=="--verify-restart"){await RestartPass();Close();return;}
        if(App.VerifyMode=="--verify-soak"){await SoakPass();Close();return;}
        if(App.VerifyMode is "--verify-service" or "--verify-service-quick" or "--verify-views"){
            await ServicePass(App.VerifyMode=="--verify-service-quick");Close();return;
        }
        await DeskPass();
        Check(!host.Armed&&!stageSharing,"No armed output or cue share on exit");
        Log("VERIFIED");Close();
    }
}

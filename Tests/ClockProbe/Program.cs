using System.Diagnostics;
using System.Globalization;
using System.Runtime;
using PaxTrack;

namespace PaxTrack;

// The comparison links the same discard timer and actual mixer. No output
// device implementation or device factory is linked into the harness.
internal interface IOutputSink : IDisposable
{
    OutputDevice Format {get;}
    int Capacity {get;}
    double LatencyMs {get;}
    void Start();
    int WaitNext(out bool starved);
    void Submit(float[] packet,int frames,Func<bool> revoked);
    void Flush();
}

static class Program
{
    const int Rate=48000, Lanes=8, Stems=24;
    static readonly ManualResetEventSlim Gate=new();
    static readonly CountdownEvent Ready=new(3);
    static readonly CountdownEvent Finished=new(3);
    static readonly Song Item=new(){Title="Timing reference",Frames=Rate,Click=true,ClickOutput=8,ClickDb=-21};
    static readonly Pcm[] Audio=new Pcm[Stems];
    static int Main(string[] args)
    {
        if(args.Length!=1 || !int.TryParse(args[0],out int seconds) || seconds is <10 or >3600)return 64;
        Console.WriteLine($"{DateTime.UtcNow:O}   Windows {Environment.OSVersion.Version}   runtime {Environment.Version}   {seconds} s per thread");
        Console.WriteLine("Simultaneous, independent 10 ms discard clocks and 24 mono test tones at one fixed frequency to 8 channels. No physical clients or media.");
        Console.WriteLine("No WPF desk, file activity, sound device, system policy edits or artificial load in this harness.");
        for(int i=0;i<Stems;i++){
            var source=new float[Rate];
            for(int f=0;f<Rate;f++)source[f]=(float)(.035*Math.Sin(2*Math.PI*400*f/Rate));
            Audio[i]=new Pcm(source,1);
            Item.Stems.Add(new Stem {Frames=Rate,Channels=1,Output=i%7+1,Stereo=false});
        }
        var runs=new[]{new Probe("Normal",ThreadPriority.Normal,false,seconds),
                       new Probe("AboveNormal",ThreadPriority.AboveNormal,false,seconds),
                       new Probe("Pro Audio",ThreadPriority.Normal,true,seconds)};
        var original=GCSettings.LatencyMode;
        try{
            if(original==GCLatencyMode.Interactive)GCSettings.LatencyMode=GCLatencyMode.SustainedLowLatency;
            foreach(var run in runs)run.Launch();
            if(!Ready.Wait(10000))throw new TimeoutException("One probe failed before warm-up.");
            Console.WriteLine($"Starting   {DateTime.UtcNow:O}   memory policy {GCSettings.LatencyMode}   MMCSS registration {runs[2].Registered}");
            Gate.Set();
            while(!Finished.Wait(TimeSpan.FromSeconds(60))){
                Console.WriteLine($"{DateTime.UtcNow:O}   "+string.Join("    ",runs.Select(x=>$"{x.Name}  delayed wakes {x.Starved}  mix misses {x.Misses}")));
            }
            foreach(var run in runs)run.Report();
        }finally{
            Gate.Set();
            if(GCSettings.LatencyMode!=original)GCSettings.LatencyMode=original;
        }
        Console.WriteLine("These clocks test timer and mixer scheduling. They do not estimate WASAPI event timing or audible glitches.");
        Console.WriteLine("VERIFIED");
        return 0;
    }

    sealed class Probe(string name,ThreadPriority priority,bool schedule,int seconds)
    {
        public string Name => name;
        public int Starved,Misses;
        public bool Registered;
        bool released;
        long frames,loops,invalid,clips,cpuBytes;
        int packets,over20,over40,over80;
        readonly double[] intervals=new double[checked(seconds*100+2)];
        readonly double[] renders=new double[checked(seconds*100+2)];
        Exception? failure;
        public void Launch(){
            var thread=new Thread(Run){Priority=priority,IsBackground=true,Name="PaxTrack test "+name};
            thread.Start();
        }
        void Run(){
            nint task=0;
            try{
                using var signal=new AutoResetEvent(false);
                using var sink=new DiscardSink(Lanes,signal);
                var packet=new float[sink.Capacity*Lanes];
                var mixer=new Mixer();
                mixer.Load(Item,Audio);mixer.SetRange(0,Rate);
                mixer.Play();
                for(int n=0;n<60;n++)mixer.Render(packet.AsSpan(0,480*Lanes),Lanes);
                mixer.Stop();mixer.Load(Item,Audio);mixer.SetRange(0,Rate);
                long before=mixer.RenderedFrames;
                if(schedule){
                    uint index=0;
                    task=WasapiAbi.AvSetMmThreadCharacteristicsW("Pro Audio",ref index);
                    Registered=task!=0;
                }
                Ready.Signal();
                Gate.Wait();
                long size=(long)seconds*Rate;
                mixer.Play();sink.Start();
                long prior=Stopwatch.GetTimestamp();
                long allocated=GC.GetAllocatedBytesForCurrentThread();
                while(frames<size){
                    int count=sink.WaitNext(out bool late);
                    if(count<=0)continue;
                    if(late)Interlocked.Increment(ref Starved);
                    int take=(int)Math.Min(count,size-frames);
                    long start=Stopwatch.GetTimestamp();
                    mixer.Render(packet.AsSpan(0,take*Lanes),Lanes);
                    long stop=Stopwatch.GetTimestamp();
                    double time=Stopwatch.GetElapsedTime(start,stop).TotalMilliseconds;
                    double gap=Stopwatch.GetElapsedTime(prior,stop).TotalMilliseconds;
                    intervals[packets]=gap;
                    renders[packets++]=time;
                    if(gap>20)over20++;
                    if(gap>40)over40++;
                    if(gap>80)over80++;
                    if(time>take*1000d/Rate)Interlocked.Increment(ref Misses);
                    frames+=take;prior=stop;
                }
                cpuBytes=GC.GetAllocatedBytesForCurrentThread()-allocated;
                clips=mixer.Clipped;loops=mixer.LoopCount;invalid=mixer.InvalidBuffers;
                if(frames!=mixer.RenderedFrames-before)throw new InvalidOperationException("Unexpected delivered frame count.");
            }catch(Exception e){failure=e;}
            finally{
                if(task!=0)released=WasapiAbi.AvRevertMmThreadCharacteristics(task);
                Finished.Signal();
            }
        }
        public void Report(){
            if(failure!=null)throw new InvalidOperationException(Name,failure);
            if(Registered&&!released)throw new InvalidOperationException("Failed to revert MMCSS.");
            if(clips!=0||invalid!=0||frames!=Rate*(long)seconds)throw new InvalidOperationException("Incorrect mix totals.");
            Array.Sort(intervals,0,packets);Array.Sort(renders,0,packets);
            int q=(int)Math.Ceiling(.999*packets)-1;
            Console.WriteLine($"PASS  {Name}   {frames} frames   {packets} pulls   {loops} wraps   invalid {invalid}   clips {clips}   measured allocation {cpuBytes} B");
            Console.WriteLine($"      delayed wakes {Starved}   mix misses {Misses}   render p99.9 {renders[q]:F3} ms   max {renders[packets-1]:F3} ms");
            Console.WriteLine($"      packet completion gap p99.9 {intervals[q]:F3} ms   max {intervals[packets-1]:F3} ms   >20 ms {over20}   >40 ms {over40}   >80 ms {over80}");
            if(schedule)Console.WriteLine($"      MMCSS registered {Registered}, released on same thread {released}");
        }
    }
}

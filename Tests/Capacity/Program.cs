using System.Diagnostics;
using System.Globalization;
using PaxTrack;

namespace PaxTrack;

// This test assembly has no WASAPI implementation. Even an unintended call
// to the default factory would fail before reaching any audio client.
internal static class WasapiSink
{
    public static IReadOnlyList<OutputDevice> Enumerate()=>throw new InvalidOperationException("No device discovery in capacity test.");
    public static IOutputSink Open(OutputDevice device,WaitHandle signal)=>throw new InvalidOperationException("No device output in capacity test.");
}

internal sealed class PacketWatch : IOutputSink
{
    readonly DiscardSink discard;
    readonly AutoResetEvent packet=new(false);
    public OutputDevice Format{get;}
    public int Capacity=>discard.Capacity;
    public double LatencyMs=>0;
    public int State;
    public long Delivered,OutOfBounds;
    public PacketWatch(OutputDevice format,WaitHandle wake){Format=format;discard=new DiscardSink(format.Channels,wake);}
    public void Start()=>discard.Start();
    public void Flush()=>discard.Flush();
    public int WaitNext(out bool starved)=>discard.WaitNext(out starved);
    public void Submit(float[] data,int frames,Func<bool> revoked)
    {
        if(revoked())return;
        int state=0;
        for(int n=0;n<frames;n++){
            int k=n*Format.Channels;
            float a=data[k],b=data[k+2];
            if(!float.IsFinite(a)||!float.IsFinite(b)||Math.Abs(a)>1||Math.Abs(b)>1)Interlocked.Increment(ref OutOfBounds);
            if(a!=0)state|=1;
            if(b!=0)state|=2;
        }
        if(revoked())return;
        Interlocked.Increment(ref Delivered);
        Volatile.Write(ref State,state);
        packet.Set();
    }
    public double Measure(Action command,int expect)
    {
        int initial=Volatile.Read(ref State);
        if(initial==expect)throw new InvalidOperationException("Expected a real transition.");
        long start=Stopwatch.GetTimestamp();
        command();
        while(Volatile.Read(ref State)!=expect)
            if(!packet.WaitOne(1250) || Stopwatch.GetElapsedTime(start).TotalSeconds>2)
                throw new InvalidOperationException($"Missing state transition {initial} to {expect}.");
        return Stopwatch.GetElapsedTime(start).TotalMilliseconds;
    }
    public void Dispose(){discard.Dispose();packet.Dispose();}
}

internal static class Capacity
{
    const int Channels=32;
    static readonly Song song=new(){Frames=Clock.Rate,MasterDb=-12};
    static readonly List<Pcm> buffers=[];
    static void Expect(bool valid,string name){if(!valid)throw new InvalidOperationException(name);}
    static Mixer MakeMixer(){
        var m=new Mixer{SmoothSplices=false};
        m.Load(song,buffers);
        m.Loop=true;
        return m;
    }

    static void Main()
    {
        CultureInfo.CurrentCulture=CultureInfo.InvariantCulture;
        Console.WriteLine($"PaxTrack capacity and response   {DateTime.UtcNow:O}   .NET {Environment.Version}");
        Console.WriteLine("64 independent stereo PCM arrays, 16 identical stereo buses. One fixed test frequency. No device clients linked.");
        for(int lane=0;lane<64;lane++){
            var data=new float[Clock.Rate*2];
            for(int i=0;i<Clock.Rate;i++){
                const int frequency=400;
                float sample=(float)(.25*Math.Sin(Math.Tau*frequency*i/Clock.Rate));
                data[2*i]=sample;data[2*i+1]=-.5f*sample;
            }
            buffers.Add(new Pcm(data,2));
            song.Stems.Add(new Stem{Channels=2,Frames=Clock.Rate,Output=2*(lane%16)+1,Stereo=true,Db=-18});
        }
        foreach(int rate in new[]{48000,32000,44100,88200,96000,176400,192000})Throughput(rate);
        Responses();
        Console.WriteLine("VERIFIED");
    }

    static void Throughput(int rate)
    {
        const int periods=2000;
        int frames=rate/100;
        var mixer=MakeMixer();
        var adapter=new OutputRate(mixer.Render,rate,Channels,frames);
        var output=new float[frames*Channels];
        var samples=new double[periods];
        mixer.Play();
        for(int i=0;i<100;i++)adapter.Fill(output);
        long before=mixer.RenderedFrames,wrapped=mixer.LoopCount;
        long allocated=GC.GetAllocatedBytesForCurrentThread();
        int misses=0;
        float high=0;
        for(int block=0;block<periods;block++)
        {
            long begin=Stopwatch.GetTimestamp();
            adapter.Fill(output);
            samples[block]=Stopwatch.GetElapsedTime(begin).TotalMilliseconds;
            if(samples[block]>10)misses++;
            for(int position=0;position<output.Length;position+=Channels){
                high=Math.Max(high,Math.Abs(output[position]));
                for(int lane=2;lane<Channels;lane++)
                    Expect(output[position+lane]==output[position+(lane&1)],"Output channel drift or mismatch.");
            }
        }
        allocated=GC.GetAllocatedBytesForCurrentThread()-allocated;
        Expect(allocated==0 && high>.01f && high<.5f && mixer.Clipped==0 && mixer.InvalidBuffers==0,"Capacity signal or allocation check failed.");
        Expect(mixer.RenderedFrames-before==periods*480 && mixer.LoopCount-wrapped==periods/100,"Loop or source clock mismatch.");
        Array.Sort(samples);
        Console.WriteLine($"PASS   {rate,6} Hz   {frames,4} frames/pull   p50 {samples[999]:F4} ms   p99 {samples[1979]:F4} ms   max {samples[^1]:F4} ms   over 10 ms {misses}   allocated {allocated} B   all 32 channels aligned");
    }

    static void Responses()
    {
        var mixer=MakeMixer();
        var format=new OutputDevice("memory","Packet witness",Channels,48000);
        PacketWatch? watch=null;
        using var host=new AudioHost(mixer.Render,(d,wake)=>watch=new PacketWatch(d,wake));
        host.Arm(format);
        var witness=watch??throw new InvalidOperationException("Missing test sink");
        Expect(SpinWait.SpinUntil(()=>Interlocked.Read(ref witness.Delivered)>=5,1500) && witness.State==0,"Arm was not silent.");
        Console.WriteLine("Software control to first observed packet over a 10 ms discard clock, including flush when muting or stopping.");
        Console.WriteLine("No physical driver, amplifier, acoustic latency or operator UI delay is represented.");
        void MuteBus(bool muted){
            for(int i=0;i<song.Stems.Count;i+=16)song.Stems[i].Mute=muted;
            mixer.Update(song);
            if(muted)host.Flush();
        }
        const int turns=100;
        var play=new double[turns];var mute=new double[turns];var unmute=new double[turns];var stop=new double[turns];
        for(int cycle=0;cycle<turns;cycle++){
            play[cycle]=witness.Measure(()=>mixer.Play(),3);
            mute[cycle]=witness.Measure(()=>MuteBus(true),2);
            Expect(host.Armed && mixer.Playing,"A bus mute must leave the other channels active.");
            unmute[cycle]=witness.Measure(()=>MuteBus(false),3);
            stop[cycle]=witness.Measure(()=>{mixer.Stop();host.Flush();},0);
        }
        foreach(var pair in new[]{("Play",play),("Mute one pair",mute),("Unmute",unmute),("Stop",stop)}){
            var timing=pair.Item2;
            Array.Sort(timing);
            Console.WriteLine($"PASS   {pair.Item1,-15}   100 transitions   p50 {timing[49]:F3} ms   p99 {timing[98]:F3} ms   max {timing[^1]:F3} ms");
        }
        witness.Measure(()=>mixer.Play(),3);
        var start=Stopwatch.GetTimestamp();
        host.Panic();
        double elapsed=Stopwatch.GetElapsedTime(start).TotalMilliseconds;
        long final=Interlocked.Read(ref witness.Delivered);
        Thread.Sleep(100);
        Expect(!host.Armed&&!host.Running&&host.Fault==null&&witness.OutOfBounds==0&&witness.Delivered==final,"Panic did not stop cleanly.");
        Console.WriteLine($"PASS   Panic returned in {elapsed:F3} ms   no subsequent packets   pressure events {host.Dropouts}   invalid samples {witness.OutOfBounds}   peak render {host.PeakRenderMs:F3} ms");
    }
}

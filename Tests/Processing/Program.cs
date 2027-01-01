using System.Diagnostics;
using PaxTrack;

static class Checks
{
    const int Rate=48_000;
    static int assertions;
    static readonly double[] Speeds=[.8,.8125,.875,.9125,.99,1,1.0125,1.1,1.2];
    static void Check(bool condition,string description)
    {
        assertions++;
        if(!condition)throw new InvalidOperationException(description);
    }
    static void Throws<T>(Action test,string name) where T:Exception
    {
        try{test();}
        catch(T){assertions++;return;}
        throw new InvalidOperationException("Unexpected success: "+name);
    }
    static Pcm Tone(int length,double hz=400,int channels=1,double other=0)
    {
        var pcm=new Pcm(new float[checked(length*channels)],channels);
        for(int i=0;i<length;i++){
            float s=(float)(.25*Math.Sin(Math.Tau*hz*i/Rate));
            pcm.Data[i*channels]=s;
            if(channels==2)pcm.Data[2*i+1]=(float)(s*other);
        }
        return pcm;
    }
    static Pcm Test(Pcm src,double speed,int shift)
    {
        Pcm result=Stretch.Render(src,speed,shift,default);
        Check(result.Channels==src.Channels,"Channel count changed");
        Check(result.Frames==(int)Math.Round(src.Frames/speed),"Incorrect frame count");
        Check(result.Data.Length==result.Frames*result.Channels,"Incomplete frame");
        Check(!ReferenceEquals(src.Data,result.Data),"Output aliases source");
        Check(result.Data.All(float.IsFinite),"Nonfinite output");
        return result;
    }
    static (double freq,double rms) Estimate(Pcm result)
    {
        int n=0; double first=0,last=0,sum=0;
        const int trim=9600;
        int end=result.Frames-trim;
        for(int i=trim;i<end;i++)
        {
            float a=result.Data[(i-1)*result.Channels],b=result.Data[i*result.Channels];
            if(a<0&&b>=0){
                double crossing=i-1+(double)a/(a-b);
                if(n++==0)first=crossing;
                last=crossing;
            }
            sum+=b*b;
        }
        Check(n>8,"No usable tone after processing");
        return ((n-1)*Rate/(last-first),Math.Sqrt(sum/(end-trim)));
    }

    static void InputValidation()
    {
        var ok=Tone(512);
        Throws<ArgumentNullException>(()=>Stretch.Render(null!,1,0,default),"null buffer");
        Throws<ArgumentException>(()=>Stretch.Render(new Pcm(null!,2),1,0,default),"null data");
        foreach(int count in new[]{-1,0,3,4,16})
            Throws<ArgumentException>(()=>Stretch.Render(new Pcm([0,0,0,0],count),1,0,default),"channel count");
        Throws<ArgumentException>(()=>Stretch.Render(new Pcm([1,2,3],2),1,0,default),"truncated stereo");
        foreach(var bad in new[]{double.NaN,double.PositiveInfinity,double.NegativeInfinity,-1,0,.79999,1.20001})
            Throws<ArgumentOutOfRangeException>(()=>Stretch.Render(ok,bad,0,default),"bad ratio");
        foreach(var bad in new[]{int.MinValue,-6,6,int.MaxValue})
            Throws<ArgumentOutOfRangeException>(()=>Stretch.Render(ok,1,bad,default),"bad shift");
        foreach(float sample in new[]{float.NaN,float.PositiveInfinity,float.NegativeInfinity,16.001f,-16.001f})
        foreach(int index in new[]{0,10240,19436}){
            var a=Tone(19437);
            a.Data[index]=sample;
            Throws<InvalidDataException>(()=>Stretch.Render(a,1,0,default),"identity invalid sample");
            Throws<InvalidDataException>(()=>Stretch.Render(a,.9,2,default),"native invalid sample");
        }
        using var cancelled=new CancellationTokenSource();
        cancelled.Cancel();
        Throws<OperationCanceledException>(()=>Stretch.Render(ok,.99,3,cancelled.Token),"pre-cancelled request");
        var identity=Test(ok,1,0);
        Check(ok.Data.SequenceEqual(identity.Data),"Identity changed data");
        Console.WriteLine("PASS  Contracts, malformed input, nonfinite samples, headroom, identity and pre-cancellation");
    }

    static void SilenceAndEdges()
    {
        int cases=0;
        foreach(var length in new[]{0,1,2,3,17,511,512,513,1023,2047,2048,2049,4095,4096,4097,48001})
        foreach(int channels in new[]{1,2})
        foreach(var k in new[]{.8,1,1.2})
        {
            var input=new Pcm(new float[length*channels],channels);
            var mute=Test(input,k,4);
            Check(mute.Data.All(x=>x==0),"Nonzero samples appeared in silence");
            if (length>0) {
                input.Data[0]=.25f;
                input.Data[(length-1)*channels]=.25f;
                var rendered=Test(input,k,-3);
                Check(rendered.Data.Max(Math.Abs)>.001f,$"A short stem disappeared: {length} frames {k}x");
                if(channels==2) Check(rendered.Data.Where((_,i)=>i%2!=0).All(x=>x==0),"Signal crossed into a muted channel");
            }
            cases++;
        }
        Console.WriteLine($"PASS  {cases} silence and edge cases, including one-frame material and zero extension");
    }

    static void Frequencies()
    {
        int cases=0;double maxCents=0,lo=1,hi=0,peak=0;
        foreach(double frequency in new[]{100d,400d,1000d,4000d}){
            var source=Tone(Rate+307,frequency);
            foreach(double k in new[]{.8,.942,1,1.117,1.2})
            for(int shift=-5;shift<=5;shift++)
            {
                var rendered=Test(source,k,shift);
                var estimate=Estimate(rendered);
                double expected=frequency*Math.Pow(2,shift/12d);
                double cents=1200*Math.Abs(Math.Log2(estimate.freq/expected));
                maxCents=Math.Max(maxCents,cents);
                lo=Math.Min(lo,estimate.rms);
                hi=Math.Max(hi,estimate.rms);
                peak=Math.Max(peak,rendered.Data.Max(Math.Abs));
                Check(cents<.1,$"{frequency} Hz {k}x {shift} st error {cents:F3} cents");
                Check(estimate.rms is >.11 and <.24,$"Unexpected gain: {estimate.rms:F4} RMS");
                cases++;
            }
        }
        Console.WriteLine($"PASS  {cases} isolated test tones, 100 to 4000 Hz, all shifts -5 through +5 at five speeds");
        Console.WriteLine($"      Worst frequency error {maxCents:F4} cents, input peak 0.25, output RMS {lo:F5}-{hi:F5}, max peak {peak:F5}");
    }

    static void PulseAlignment()
    {
        int[] events=[10,10131,21190,33110,64000,75000,95501,120302,150012,192084,225210,239980];
        var a=new float[240000];
        foreach(int f in events)a[f]=.5f;
        int cases=0,worst=0;
        foreach(var speed in Speeds)
        foreach(int shift in new[]{-5,-1,0,1,5})
        {
            var b=Test(new Pcm(a,1),speed,shift).Data;
            foreach(int f in events)
            {
                int n=(int)Math.Round(f/speed);
                int peak=n;
                for(int q=Math.Max(0,n-3600);q<Math.Min(n+3600,b.Length);q++)
                    if(Math.Abs(b[q])>Math.Abs(b[peak]))peak=q;
                int deviation=Math.Abs(peak-n);
                worst=Math.Max(worst,deviation);
                Check(deviation<=48,$"Pulse displacement {deviation} frames at {f} with {speed}x and {shift} semitones");
                Check(Math.Abs(b[peak])>.02,"Pulse too quiet");
                cases++;
            }
        }
        Console.WriteLine($"PASS  {cases} isolated pulse peaks, nine speeds, five shifts, worst displacement {worst} frames ({worst*1000.0/Rate:F4} ms)");
    }

    static void StereoAndRepeatability()
    {
        double worst=0;
        foreach(double factor in new[]{-2d,-1d,0d,.5d,1d,2d})
        foreach(double k in new[]{.8,1,1.2})
        foreach(int shift in new[]{-5,5})
        {
            var a=Tone(62431,400,2,factor);
            var snapshot=a.Data.ToArray();
            var b=Test(a,k,shift);
            var again=Test(a,k,shift);
            Check(snapshot.SequenceEqual(a.Data),"Source samples were mutated");
            Check(b.Data.SequenceEqual(again.Data),"Repeated renders differ");
            for(int i=0;i<b.Data.Length;i+=2)
                worst=Math.Max(worst,Math.Abs(b.Data[i]*factor-b.Data[i+1]));
        }
        Check(worst<.0001,$"Stereo scaling error {worst}");
        var shared=Tone(51807,400,2,-1);
        var reference=Test(shared,.87225,-3);
        var concurrent=Enumerable.Range(0,4).Select(_=>Task.Run(()=>Stretch.Render(shared,.87225,-3,default))).ToArray();
        Task.WaitAll(concurrent);
        foreach(var job in concurrent)Check(reference.Data.SequenceEqual(job.Result.Data),"Parallel prepares differ");
        Console.WriteLine($"PASS  Stereo silence, equal level, half level and inverse polarity, max residual {worst:E3}. Repeated and concurrent prepares are bit-identical");
    }

    static void StereoImage()
    {
        const int N=2*Rate;
        var tone=Tone(N,400,2);
        for(int i=0;i<N;i++)tone.Data[i*2+1]=(float)(.25*Math.Cos(Math.Tau*400*i/Rate));
        var input=new Pcm(new float[N*2],2);
        int[] left=[12001,50102,83519],right=[28043,64191];
        foreach(int n in left)input.Data[2*n]=.5f;
        foreach(int n in right)input.Data[2*n+1]=.5f;
        double maxCorr=0,maxError=0,maxBleed=0;
        foreach(var speed in new[]{.8,1,1.2})
        foreach(var shift in new[]{-5,0,5})
        {
            var result=Test(tone,speed,shift);
            double ll=0,rr=0,lr=0;
            for(int n=10000;n<result.Frames-10000;n++)
            {
                double l=result.Data[2*n],r=result.Data[2*n+1];
                ll+=l*l;rr+=r*r;lr+=l*r;
            }
            maxCorr=Math.Max(maxCorr,Math.Abs(lr/Math.Sqrt(ll*rr)));
            maxError=Math.Max(maxError,Math.Abs(10*Math.Log10(ll/rr)));
            Check(Math.Abs(lr/Math.Sqrt(ll*rr))<.02,"Quadrature test lost stereo phase");
            Check(Math.Abs(10*Math.Log10(ll/rr))<.2,"Stereo level imbalance");
            var pulses=Test(input,speed,shift);
            for(int c=0;c<2;c++)
            foreach(int f in (c==0?left:right)){
                int n=(int)Math.Round(f/speed);
                int peak=n;
                for(int i=n-3000;i<n+3000;i++)
                {
                    if(Math.Abs(pulses.Data[i*2+c])>Math.Abs(pulses.Data[peak*2+c]))peak=i;
                    maxBleed=Math.Max(maxBleed,Math.Abs(pulses.Data[i*2+1-c]));
                }
                Check(Math.Abs(peak-n)<=48,"True stereo test pulse timing error");
                Check(Math.Abs(pulses.Data[peak*2+c])>.01,"True stereo pulse missing");
            }
        }
        Check(maxBleed<.00001,$"Stereo pulse leaked into opposite lane: {maxBleed:E3}");
        Console.WriteLine($"PASS  Independent stereo pulses, peak inactive-channel value {maxBleed:E3}. Quadrature correlation error {maxCorr:F6}, max level mismatch {maxError:F5} dB");
    }

    static void AntiAlias()
    {
        var high=Tone(48000,21000);
        var result=Test(high,1,5);
        double rms=0;
        const int trim=9600;
        for(int i=trim;i<result.Frames-trim;i++)rms+=result.Data[i]*result.Data[i];
        rms=Math.Sqrt(rms/(result.Frames-2*trim));
        double attenuation=20*Math.Log10(Math.Max(1e-14,rms)/(.25/Math.Sqrt(2)));
        Check(attenuation< -70,$"Out-of-band rejection only {attenuation:F3} dB");
        Console.WriteLine($"PASS  21 kHz steady tone at +5 semitones, energy above Nyquist suppressed by {-attenuation:F2} dB relative to input RMS");
    }

    static void MidCancellation()
    {
        var input=Tone(Rate*30,400,2,.5);
        using var cancel=new CancellationTokenSource();
        var task=Task.Run(()=>Stretch.Render(input,.81,5,cancel.Token));
        Thread.Sleep(40);
        Check(!task.IsCompleted,"Cancel test completed before the cancellation request");
        var sw=Stopwatch.StartNew();
        cancel.Cancel();
        Throws<OperationCanceledException>(()=>task.GetAwaiter().GetResult(),"in-flight cancellation");
        Check(sw.ElapsedMilliseconds<2000,"Cancellation response exceeded two seconds");
        Console.WriteLine($"PASS  In-flight cancellation of 30 s stereo material returned in {sw.Elapsed.TotalMilliseconds:F2} ms");
    }

    static void LongRun()
    {
        const int seconds=180;
        var signal=new Pcm(new float[seconds*Rate+179],1);
        int[] anchors=[57,Rate*33+777,Rate*72+451,Rate*136+94,Rate*179+1234];
        foreach(int x in anchors)signal.Data[x]=.5f;
        int worst=0;
        var watch=Stopwatch.StartNew();
        foreach(var speed in new[]{.812345,1.11891}){
            var output=Test(signal,speed,3);
            foreach(int p in anchors){
                int expected=(int)Math.Round(p/speed);
                int peak=expected;
                for(int i=Math.Max(0,expected-4096);i<Math.Min(output.Frames,expected+4096);i++)
                    if(Math.Abs(output.Data[i])>Math.Abs(output.Data[peak]))peak=i;
                Check(Math.Abs(output.Data[peak])>.02,"Long-run pulse missing");
                worst=Math.Max(worst,Math.Abs(peak-expected));
            }
        }
        Check(worst<=48,$"Clock drift of {worst} frames");
        Console.WriteLine($"PASS  Two {seconds} s mono pulse tests at nonintegral speeds, worst anchor deviation {worst} frames, wall time {watch.Elapsed.TotalSeconds:F3} s");
        var steady=Tone(30*Rate,400,2);
        for(int i=0;i<steady.Frames;i++)steady.Data[i*2+1]=(float)(.25*Math.Cos(Math.Tau*400*i/Rate));
        watch.Restart();
        var transformed=Test(steady,.92,4);
        watch.Stop();
        Console.WriteLine($"INFO  30 s stereo steady tone prepared in {watch.Elapsed.TotalSeconds:F3} s ({30/watch.Elapsed.TotalSeconds:F2}x wall speed) to {transformed.Frames:N0} output frames");
    }
    public static int Main()
    {
        var timer=Stopwatch.StartNew();
        Console.WriteLine($"PaxTrack processing tests   {DateTime.UtcNow:O}");
        Console.WriteLine($"Runtime {Environment.Version}, x64={Environment.Is64BitProcess}, {Rate} Hz. Memory only. No audio endpoint.");
        try{
            InputValidation();SilenceAndEdges();Frequencies();PulseAlignment();
            StereoAndRepeatability();StereoImage();AntiAlias();MidCancellation();LongRun();
            Console.WriteLine($"PASS  {assertions} assertions in {timer.Elapsed.TotalSeconds:F3} s");
            return 0;
        }catch(Exception e){Console.WriteLine($"FAIL after {assertions} assertions: {e}");return 1;}
    }
}

using System.Diagnostics;
using System.Runtime;

namespace PaxTrack;

internal sealed partial class Desk
{
    Timing? timing;
    RenderAudio TestRenderer()
    {
        if(!App.Testing)throw new InvalidOperationException("Diagnostic renderer unavailable.");
        if(App.VerifyMode!="--verify-views" && !App.VerifyMode.StartsWith("--verify-service",StringComparison.Ordinal))return mix.Render;
        timing=new Timing(mix);
        return timing.Observe;
    }

    // Preallocated instrumentation for the memory-only endurance run. The
    // production endpoint and normal discard path call the mixer directly.
    sealed class Timing(Mixer mixer)
    {
        readonly int[] buckets=new int[10001];
        readonly (double At,double Render,double Pause,int Frames)[] slow=new (double,double,double,int)[32];
        readonly (double At,double Wait,double Pause,int Frames)[] waits=new (double,double,double,int)[32];
        int lateWakes;
        readonly long epoch=Stopwatch.GetTimestamp();
        public void WaitPressure(long begin,TimeSpan before,int frames)
        {
            if(lateWakes<waits.Length)
                waits[lateWakes]=(Stopwatch.GetElapsedTime(epoch,begin).TotalSeconds,
                    Stopwatch.GetElapsedTime(begin).TotalMilliseconds,(GC.GetTotalPauseDuration()-before).TotalMilliseconds,frames);
            lateWakes++;
        }
        long samples;
        int missed;
        double peak;
        public void Observe(Span<float> packet,int lanes)
        {
            bool running=mixer.Playing;
            long begin=Stopwatch.GetTimestamp();
            var before=GC.GetTotalPauseDuration();
            mixer.Render(packet,lanes);
            var after=GC.GetTotalPauseDuration();
            if(!running)return;
            double interval=Stopwatch.GetElapsedTime(begin).TotalMilliseconds;
            samples++;
            int n=(int)Math.Min(buckets.Length-1,Math.Ceiling(100*interval));
            buckets[n]++;
            peak=Math.Max(peak,interval);
            int frames=packet.Length/lanes;
            if(interval>frames*1000d/Clock.Rate)
            {
                if(missed<slow.Length)
                    slow[missed]=(Stopwatch.GetElapsedTime(epoch,begin).TotalSeconds,interval,(after-before).TotalMilliseconds,frames);
                missed++;
            }
        }
        double Quantile(double fraction)
        {
            long remain=(long)Math.Ceiling(samples*fraction);
            for(int i=0;i<buckets.Length;i++)if((remain-=buckets[i])<=0)return i*.01;
            return double.NaN;
        }

        public void Report(Action<string> write)
        {
            write($"Instrumented playing callbacks {samples}   p50 {Quantile(.5):F2} ms   p99 {Quantile(.99):F2} ms   p99.9 {Quantile(.999):F2} ms   max {peak:F3} ms   missed {missed}   percentiles rounded up to 0.01 ms");
            write($"Discard wake-ups missing two or more 10 ms deadlines   {lateWakes}");
            foreach(var entry in waits.Take(Math.Min(waits.Length,lateWakes)))
                write($"Clock pressure at {entry.At:F3}s   wait {entry.Wait:F3} ms   catch-up packet {entry.Frames} frames   coincident change in process GC pause time {entry.Pause:F3} ms");
            foreach(var entry in slow.Take(Math.Min(slow.Length,missed)))
                write($"Timing observation at {entry.At:F3}s   {entry.Frames} frames   render {entry.Render:F3} ms   coincident change in process GC pause time {entry.Pause:F3} ms");
            write($"Process collection counts   gen0 {GC.CollectionCount(0)}   gen1 {GC.CollectionCount(1)}   gen2 {GC.CollectionCount(2)}   total process GC pause time {GC.GetTotalPauseDuration().TotalMilliseconds:F3} ms");
        }
    }
}

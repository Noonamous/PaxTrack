using System.Diagnostics;

namespace PaxTrack;

/// <summary>
/// A private clock followed by a bit bucket. Same deadlines as the Windows sink,
/// with a plain timed wait in place of its waitable timer. No audio client.
/// </summary>
internal sealed class DiscardSink : IOutputSink
{
    private const int Quantum = Clock.Rate / 100; // 10 ms
    private const int Periods = 3;
    private static readonly long Step = Stopwatch.Frequency / 100;
    private readonly WaitHandle command;
    private long next;

    internal DiscardSink(int channels, WaitHandle command)
    {
        Format = new OutputDevice("", "Discard", channels, Clock.Rate);
        this.command = command;
        DevelopmentHost.PreciseWaits();
    }

    public OutputDevice Format { get; }
    public int Capacity => Quantum * Periods;
    public double LatencyMs => 0;
    public void Start() => next = Stopwatch.GetTimestamp() + Step;

    public int WaitNext(out bool starved)
    {
        starved = false;
        long now;
        while ((now = Stopwatch.GetTimestamp()) < next)
        {
            // Round up. Deadlines are absolute, so a late wake does not add up.
            int wait = (int)((next - now) * 1000 / Stopwatch.Frequency) + 1;
            if (command.WaitOne(wait)) return 0;
        }

        // Process missed time in bounded chunks without dropping source frames.
        // Keep the original deadlines through ordinary scheduling jitter. On a
        // sleep/resume-sized stall, rebase so a rehearsal cannot suddenly skip
        // ahead by minutes. Each late pull still contributes to telemetry.
        long periods = 1 + Math.Max(0, now - next) / Step;
        starved = periods >= Periods;
        long take = Math.Min(periods, Periods);
        next = periods > 25 ? now + Step : next + take * Step;
        return (int)take * Quantum;
    }

    public void Submit(float[] packet, int frames, Func<bool> revoked) { }
    public void Flush() => Start();
    public void Dispose() { }
}

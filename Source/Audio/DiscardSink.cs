using System;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using Microsoft.Win32.SafeHandles;

namespace PaxTrack;

/// <summary>
/// A private clock followed by a bit bucket. Keeps cue timing independent of
/// WPF dispatch, without a microphone, virtual cable, driver or audio client.
/// </summary>
internal sealed class DiscardSink : IOutputSink
{
    private const int Quantum = Clock.Rate / 100; // 10 ms
    private const int Periods = 3;
    private static readonly long Step = Stopwatch.Frequency / 100;
    private readonly DeadlineTimer timer = new();
    private readonly WaitHandle[] wait;
    private long next;

    internal DiscardSink(int channels, WaitHandle command)
    {
        Format = new OutputDevice("", "Discard", channels, Clock.Rate);
        wait = [command, timer];
    }

    public OutputDevice Format { get; }
    public int Capacity => Quantum * Periods;
    public double LatencyMs => 0;
    public void Start() => next = Stopwatch.GetTimestamp() + Step;

    public int WaitNext(out bool starved)
    {
        starved = false;
        long now = Stopwatch.GetTimestamp();
        if (now < next)
        {
            timer.Schedule(next - now);
            if (WaitHandle.WaitAny(wait) == 0) return 0;
            now = Stopwatch.GetTimestamp();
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
    public void Dispose() => timer.Dispose();

    private sealed class DeadlineTimer : WaitHandle
    {
        internal DeadlineTimer()
        {
            const uint highResolution = 2, synchronizeAndSet = 0x100002;
            SafeWaitHandle handle = CreateWaitableTimerExW(0, 0, highResolution, synchronizeAndSet);
            if (handle.IsInvalid)
            {
                handle.Dispose();
                handle = CreateWaitableTimerExW(0, 0, 0, synchronizeAndSet);
                if (handle.IsInvalid) throw new Win32Exception(Marshal.GetLastWin32Error());
            }
            SafeWaitHandle = handle;
        }

        internal void Schedule(long ticks)
        {
            // Negative = relative due time in units of 100 ns.
            long due = -Math.Max(1L, ticks * 10_000_000 / Stopwatch.Frequency);
            if (!SetWaitableTimer(SafeWaitHandle, ref due, 0, 0, 0, false))
                throw new Win32Exception(Marshal.GetLastWin32Error());
        }

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        private static extern SafeWaitHandle CreateWaitableTimerExW(
            nint attributes, nint name, uint flags, uint access);

        [DllImport("kernel32.dll", ExactSpelling = true, SetLastError = true)]
        [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static extern bool SetWaitableTimer(SafeWaitHandle timer, ref long time,
            int period, nint callback, nint argument, [MarshalAs(UnmanagedType.Bool)] bool resume);
    }
}

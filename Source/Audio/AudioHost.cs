using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using System.Threading.Tasks;

namespace PaxTrack;

/// <summary>
/// Owns one pull clock. Nothing starts in the constructor. There is no default
/// endpoint, persisted arm state, implicit reconnection or device fallback.
/// Stop transport before changing the sink. Control calls belong off the render thread.
/// </summary>
public sealed class AudioHost : IDisposable
{
    private readonly RenderAudio render;
    private readonly Func<OutputDevice, WaitHandle, IOutputSink> openDevice;
    private readonly object control = new();
    private volatile Session? current;
    private bool disposed;

    public AudioHost(RenderAudio render) : this(render, WasapiSink.Open) { }

    // Tests inject an in-memory endpoint through the same lifecycle as a real one.
    internal AudioHost(RenderAudio render, Func<OutputDevice, WaitHandle, IOutputSink> openDevice)
    {
        this.render = render ?? throw new ArgumentNullException(nameof(render));
        this.openDevice = openDevice ?? throw new ArgumentNullException(nameof(openDevice));
    }

    /// <summary>Enumerate only. This never initializes or starts a stream.</summary>
    public static IReadOnlyList<OutputDevice> Devices() => WasapiSink.Enumerate();
    public bool Armed => Device is not null;
    public bool Running => current?.Active == true;
    internal bool Discarding => current is { Active: true, Requested: null };
    public OutputDevice? Device => current is { Active: true } session ? session.Requested : null;
    public string? Fault => current?.Fault;

    // These values are per session and survive panic for diagnosis.
    public long Dropouts => current?.Dropouts ?? 0;
    public long LatePulls => current?.LatePulls ?? 0;
    public long SlowFills => current?.SlowFills ?? 0;
    public bool MultimediaScheduling => current is { Active: true, Scheduled: true };
    public double LatencyMs => current?.LatencyMs ?? 0;
    public double PeakRenderMs => current?.PeakRenderMs ?? 0;
    public long Packets => current?.Packets ?? 0;
    public long OutputFrames => current?.OutputFrames ?? 0;

    /// <summary>Run the mixer at real-time speed without opening any audio device.</summary>
    public void StartDiscard(int channels = 8) => Start(null, channels);

    /// <summary>Use the selected endpoint only. Pass the original enumeration result.</summary>
    public void Arm(OutputDevice device)
    {
        if (device == null)
        {
            Panic();
            throw new ArgumentNullException(nameof(device));
        }
        Start(device, device.Channels);
    }

    private void Start(OutputDevice? device, int channels)
    {
        Session next;
        lock (control)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (!Retire())
                throw new InvalidOperationException("The previous audio session is still closing. Output is blocked.");
            if (channels is < 1 or > 32)
                throw new ArgumentOutOfRangeException(nameof(channels), "Select 1 to 32 output channels.");
            if (device != null && (string.IsNullOrWhiteSpace(device.Id) ||
                string.IsNullOrWhiteSpace(device.Name) || device.Rate is < 32_000 or > 192_000))
                throw new ArgumentException("Select a supported device from a fresh scan.", nameof(device));

            current = next = new Session(render, openDevice, device, channels);
            next.Start();
        }
        // Do not hold the lifecycle lock while a driver is opening. Panic can
        // cancel startup, including a driver that eventually returns after timeout.
        if (!next.Ready.Wait(TimeSpan.FromSeconds(4)))
        {
            lock (control)
            {
                if (current == next)
                {
                    next.Fail("Audio startup timed out. Output is blocked.");
                    Retire();
                }
            }
            throw new TimeoutException("Audio startup timed out. Check your interface and try again.");
        }
        if (!next.Ready.Result || !next.Active)
            throw new InvalidOperationException(next.Fault ?? "Audio startup was cancelled.");
    }

    /// <summary>Discard buffered sound and rate-converter history on a discontinuity.</summary>
    public void Flush()
    {
        lock (control)
        {
            if (current is not { Active: true } session) return;
            if (!session.Flush())
            {
                session.Fail("The output queue did not reset in time. Output is blocked.");
                Retire();
            }
        }
    }

    /// <summary>Revoke output immediately, wake the owner and close without changing devices.</summary>
    public void Panic()
    {
        // Tell even a worker whose controller is currently waiting on Flush.
        current?.Revoke();
        lock (control) Retire();
    }

    private bool Retire()
    {
        if (current == null) return true;
        return current.Stop();
    }

    public void Dispose()
    {
        current?.Revoke();
        lock (control)
        {
            disposed = true;
            Retire();
        }
    }

    private sealed class Session
    {
        private readonly RenderAudio render;
        private readonly Func<OutputDevice, WaitHandle, IOutputSink> openDevice;
        private readonly int channels;
        private readonly Thread worker;
        private readonly TaskCompletionSource<bool> ready =
            new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly AutoResetEvent command = new(false);
        private readonly AutoResetEvent flushed = new(false);
        private volatile bool stop;
        private volatile bool active;
        private volatile bool flush;
        private bool released;
        private string? fault;
        private long dropouts, latePulls, slowFills, peakTicks, packets, frames;
        private volatile bool scheduled;
        private double latency;

        internal Session(RenderAudio render, Func<OutputDevice, WaitHandle, IOutputSink> openDevice,
                         OutputDevice? device, int channels)
        {
            this.render = render;
            this.openDevice = openDevice;
            Requested = device;
            this.channels = channels;
            worker = new Thread(Run)
            {
                Name = device == null ? "PaxTrack discard" : "PaxTrack WASAPI",
                IsBackground = true,
                Priority = ThreadPriority.Normal
            };
            worker.SetApartmentState(ApartmentState.MTA);
        }

        internal OutputDevice? Requested { get; }
        internal bool Active => active && !stop && Fault == null;
        internal string? Fault => Volatile.Read(ref fault);
        internal Task<bool> Ready => ready.Task;
        internal long Dropouts => Interlocked.Read(ref dropouts);
        internal long LatePulls => Interlocked.Read(ref latePulls);
        internal long SlowFills => Interlocked.Read(ref slowFills);
        internal bool Scheduled => scheduled;
        internal double PeakRenderMs => 1_000d * Interlocked.Read(ref peakTicks) / Stopwatch.Frequency;
        internal double LatencyMs => Volatile.Read(ref latency);
        internal long Packets => Interlocked.Read(ref packets);
        internal long OutputFrames => Interlocked.Read(ref frames);

        internal void Start() => worker.Start();
        internal void Revoke() => stop = true;
        internal void Fail(string message)
        {
            stop = true;
            Interlocked.CompareExchange(ref fault, message, null);
        }

        internal bool Stop()
        {
            if (released) return true;
            stop = true;
            command.Set();
            // A misbehaving driver or callback cannot hold the UI indefinitely.
            // The old session stays revoked, and a second clock may not start.
            if (Thread.CurrentThread == worker || !worker.Join(400))
            {
                Fail("The audio worker did not close in time. No new output can start until it exits.");
                return false;
            }
            command.Dispose();
            flushed.Dispose();
            released = true;
            return true;
        }

        internal bool Flush()
        {
            if (Thread.CurrentThread == worker) return false;
            flush = true;
            command.Set();
            return flushed.WaitOne(400);
        }

        private void Run()
        {
            try
            {
                using var sink = Requested == null
                    ? (IOutputSink)new DiscardSink(channels, command)
                    : openDevice(Requested, command);
                if (stop) return;
                if (Requested != null && Requested != sink.Format)
                    throw new InvalidOperationException("The selected output changed. Rescan and check routing.");
                int rate = sink.Format.Rate;
                int capacity = sink.Capacity;
                if (capacity < 1 || capacity > rate / 2)
                    throw new InvalidOperationException("Unusable output buffer size.");
                var packet = new float[capacity * channels];
                Func<bool> revoked = () => stop || flush;
                var adapter = new OutputRate(render, rate, channels, capacity);
                Volatile.Write(ref latency, sink.LatencyMs + adapter.DelayMs);
                if (stop) return;
                // Keep live and silent render workers on the same scheduling
                // policy. The registration is private to this thread, with a
                // normal, observable fallback when MMCSS is unavailable.
                using var schedule = new RenderSchedule();
                scheduled = schedule.Active;
                if (stop) return;
                sink.Start(); // Device preroll is silence only.
                if (stop) return;
                active = true;
                ready.TrySetResult(true);

                try
                {
                    while (!stop)
                    {
                        if (flush)
                        {
                            adapter.Reset();
                            sink.Flush();
                            flush = false;
                            flushed.Set();
                            continue;
                        }

                        int count = sink.WaitNext(out bool starved);
                        if (stop || flush || count == 0) continue;
                        if (count < 0 || count > capacity)
                            throw new InvalidOperationException("The output reported an invalid packet size.");
                        long before = Stopwatch.GetTimestamp();
                        adapter.Fill(packet.AsSpan(0, count * channels));
                        if (stop || flush) continue;
                        long rendered = Stopwatch.GetTimestamp() - before;
                        if (rendered > peakTicks) Interlocked.Exchange(ref peakTicks, rendered);
                        bool late = rendered * rate > (long)count * Stopwatch.Frequency;
                        if (starved) Interlocked.Increment(ref latePulls);
                        if (late) Interlocked.Increment(ref slowFills);
                        if (late || starved) Interlocked.Increment(ref dropouts);

                        if (Requested != null && rendered > Stopwatch.Frequency / 4)
                            throw new TimeoutException("Audio rendering stalled. Output stopped.");
                        if (stop || flush) continue;
                        sink.Submit(packet, count, revoked);
                        Interlocked.Increment(ref packets);
                        Interlocked.Add(ref frames, count);
                    }
                }
                finally { active = false; }
            }
            catch (Exception ex)
            {
                string reason = ex switch
                {
                    COMException { HResult: unchecked((int)0x88890004) } =>
                        "The audio device was removed or changed. Rescan and check routing.",
                    COMException { HResult: unchecked((int)0x88890010) } =>
                        "Windows Audio is unavailable. Check the service and rescan.",
                    COMException com => $"Windows audio failed (0x{com.HResult:X8}). Rescan and check routing.",
                    _ => ex.Message
                };
                Fail(reason);
            }
            finally
            {
                active = false;
                ready.TrySetResult(false);
                flushed.Set();
            }
        }
    }
}

// One lease, acquired and reverted inside Session.Run. No service startup,
// registry changes, process-wide priority changes or global timer settings.
internal sealed class RenderSchedule : IDisposable
{
    private nint handle;
    internal bool Active => handle != 0;
    internal bool Reverted { get; private set; }

    internal RenderSchedule()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            uint index = 0;
            handle = WasapiAbi.AvSetMmThreadCharacteristicsW("Pro Audio", ref index);
        }
        catch (Exception error) when (error is DllNotFoundException or EntryPointNotFoundException)
        {
            handle = 0;
        }
    }

    public void Dispose()
    {
        if (handle == 0) return;
        var owned = handle;
        handle = 0;
        Reverted = WasapiAbi.AvRevertMmThreadCharacteristics(owned);
    }
}

/// <summary>Only the owning render thread touches an opened sink.</summary>
internal interface IOutputSink : IDisposable
{
    OutputDevice Format { get; }
    int Capacity { get; }
    double LatencyMs { get; }
    void Start();
    int WaitNext(out bool starved);
    void Submit(float[] packet, int frames, Func<bool> revoked);
    void Flush();
}

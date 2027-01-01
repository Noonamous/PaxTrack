using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Channels;

namespace PaxTrack;

/// <summary>
/// Optional, local display signal. Constructing this object has no file effects.
/// Tick is called from the desk. No path here subscribes to device callbacks.
/// </summary>
public sealed class StageFeed : IDisposable
{
    readonly object gate = new();
    volatile Session? current;
    volatile string? lastError;
    bool disposed;

    public StageFeed(string dataHome)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataHome);
        if (!Path.IsPathFullyQualified(dataHome))
            throw new ArgumentException("Use an absolute data folder.", nameof(dataHome));
        FilePath = Path.Combine(Path.GetFullPath(dataHome), "Stage", "status-v1.json");
    }

    public string FilePath { get; }
    public bool Enabled => current?.Active == true;
    public string? Error => current?.Fault ?? lastError;

    /// <summary>Only call in response to the operator's explicit permission for this set.</summary>
    public void Enable()
    {
        lock (gate)
        {
            ObjectDisposedException.ThrowIf(disposed, this);
            if (Enabled) return;
            Stop();
            if (current != null)
                throw new IOException("The previous stage writer is still closing. Wait before trying again.");
            lastError = null;
            try { current = new Session(FilePath); }
            catch (Exception ex) { lastError = ex.Message; throw; }
        }
    }

    /// <summary>Single control-thread producer. The worker only sees a small immutable projection.</summary>
    public void Tick(Song song, Mixer mixer, bool armed) => current?.Offer(song, mixer, armed);

    public void Disable() { lock (gate) Stop(); }

    void Stop()
    {
        var session = current;
        if (session == null) return;
        session.Cancel();
        if (!session.Done.Wait(750))
        {
            lastError = "Stage writer is still closing. The last snapshot expires after two seconds.";
            return;
        }
        lastError = session.Fault;
        current = null;
    }

    public void Dispose()
    {
        lock (gate)
        {
            if (disposed) return;
            disposed = true;
            Stop();
        }
    }

    sealed class Session
    {
        readonly StageFiles files;
        readonly string id = Guid.NewGuid().ToString("N");
        readonly Channel<(StageEnvelope Value,long Captured)> queue = Channel.CreateBounded<(StageEnvelope,long)>(
            new BoundedChannelOptions(1) { FullMode = BoundedChannelFullMode.DropOldest, SingleReader = true,
                AllowSynchronousContinuations = false });
        long sequence;
        long lastOffer;
        long lastWrite;
        StageSignal? previous;
        volatile bool active = true;
        string? fault;
        internal bool Active => active;
        internal string? Fault => Volatile.Read(ref fault);
        internal Task Done { get; }

        internal Session(string path)
        {
            files = new StageFiles(path);
            try { Done = Task.Run(Write); }
            catch { files.Dispose(); throw; }
        }

        internal void Offer(Song song, Mixer mixer, bool armed)
        {
            if (!active) return;
            long now = Stopwatch.GetTimestamp();
            if (lastOffer != 0 && Stopwatch.GetElapsedTime(lastOffer, now).TotalMilliseconds < 125) return;
            lastOffer = now;
            try
            {
                var signal = mixer.StageStatus(song, armed);
                // Paused or otherwise unchanged status gets one heartbeat per second.
                if (signal == previous && Stopwatch.GetElapsedTime(lastWrite, now).TotalSeconds < 1) return;
                previous = signal;
                lastWrite = now;
                var frame = StageEnvelope.At(id, ++sequence, signal, DateTime.UtcNow);
                queue.Writer.TryWrite((frame, now));
            }
            catch (Exception ex) { Fail(ex); }
        }

        void Fail(Exception ex)
        {
            Interlocked.CompareExchange(ref fault, ex.Message, null);
            Cancel();
        }

        internal void Cancel()
        {
            active = false;
            queue.Writer.TryComplete();
        }

        async Task Write()
        {
            try
            {
                await foreach (var item in queue.Reader.ReadAllAsync().ConfigureAwait(false))
                {
                    if (!active) break;
                    bool Fresh() => active && Stopwatch.GetElapsedTime(item.Captured).TotalMilliseconds < StageEnvelope.TtlMs;
                    if (Fresh()) files.Publish(item.Value, Fresh);
                }
            }
            catch (Exception ex) { Fail(ex); }
            finally
            {
                active = false;
                try { files.Revoke(id); }
                catch (Exception ex) { Fail(ex); }
                try { files.Dispose(); }
                catch (Exception ex) { Fail(ex); }
            }
        }
    }
}

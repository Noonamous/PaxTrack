using System.Diagnostics;

namespace PaxTrack;

/// <summary>
/// One CoreAudio output, chosen by its stable identifier. The render worker fills
/// a short queue. A C callback on the device's own real-time thread empties it.
/// Channel order, sample rate and device settings are used exactly as found.
/// </summary>
internal sealed unsafe class CoreAudioSink : IOutputSink
{
    private readonly ICoreAudio system;
    private readonly WaitHandle command;
    private uint device;
    private nint queue, attachment;
    private bool watching, started;
    private int quantum;
    private ulong lastCycle, lastUnderrun;
    private long lastProgress;

    public OutputDevice Format { get; private set; } = null!;
    public int Capacity { get; private set; }
    public double LatencyMs { get; private set; }

    private CoreAudioSink(ICoreAudio system, WaitHandle command) => (this.system, this.command) = (system, command);

    internal static IReadOnlyList<OutputDevice> Enumerate() =>
        OperatingSystem.IsMacOS() ? Enumerate(new CoreAudio()) : [];

    internal static IReadOnlyList<OutputDevice> Enumerate(ICoreAudio system)
    {
        var results = new List<OutputDevice>();
        foreach (uint item in system.Devices())
        {
            try
            {
                if (system.Alive(item) && !system.Hidden(item) && system.Streams(item).Sum() > 0) results.Add(Describe(system, item));
            }
            catch (Exception ex) when (ex is CoreAudioException or NotSupportedException or OverflowException)
            {
                // One unsupported or disappearing item must not hide usable devices.
            }
        }
        results.Sort((a, b) =>
        {
            int name = StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name);
            return name != 0 ? name : StringComparer.Ordinal.Compare(a.Id, b.Id);
        });
        return results.AsReadOnly();
    }

    private static OutputDevice Describe(ICoreAudio system, uint item)
    {
        string id = system.Uid(item), name = system.Name(item);
        double rate = system.Rate(item);
        int channels = system.Streams(item).Sum();
        if (id.Length == 0 || string.IsNullOrWhiteSpace(name) || channels is < 1 or > 32 ||
            !double.IsInteger(rate) || rate is < 32_000 or > 192_000 || !system.FloatStreams(item))
            throw new NotSupportedException("Unsupported output format. Try 48 kHz in Audio MIDI Setup.");
        return new OutputDevice(id, name, channels, (int)rate) { ChannelMask = system.SpeakerMask(item, channels) };
    }

    internal static IOutputSink Open(OutputDevice selected, WaitHandle command) => Open(new CoreAudio(), selected, command);

    internal static IOutputSink Open(ICoreAudio system, OutputDevice selected, WaitHandle command)
    {
        var sink = new CoreAudioSink(system, command);
        try
        {
            sink.Configure(selected);
            return sink;
        }
        catch
        {
            sink.Dispose();
            throw;
        }
    }

    private void Configure(OutputDevice selected)
    {
        // The exact identifier is used even if it is also the default output.
        device = system.Devices().FirstOrDefault(item => Matches(item, selected.Id));
        if (device == 0 || !system.Alive(device))
            throw new NotSupportedException("The selected output is no longer active. Rescan audio devices.");
        Format = Describe(system, device);
        if (Format != selected)
            throw new InvalidOperationException("The device or speaker map changed. Rescan and check routing.");
        int owner = system.Owner(device);
        if (owner != -1 && owner != Environment.ProcessId)
            throw new InvalidOperationException("Another app has exclusive use of this output. Close it and rescan.");

        int cycle = system.BufferFrames(device);
        // Three device cycles, and never less than 50 ms. Rebuilding a 24-lane view can hold
        // every managed thread for about 25 ms. A stop never waits for this queue to drain.
        long frames = Math.Max(3L * cycle, Format.Rate / 20);
        if (cycle < 1 || frames > Format.Rate / 2)
            throw new NotSupportedException("The audio device reported an unusable buffer.");
        Capacity = (int)frames;
        quantum = Math.Min(cycle, Capacity / 3);
        LatencyMs = 1_000d * (Capacity + cycle + system.DelayFrames(device)) / Format.Rate;
        queue = MacNative.PaxSinkCreate(Format.Channels, Capacity);
        if (queue == 0) throw new InsufficientMemoryException("There is not enough memory to open this output.");
        system.Watch(device, queue, true);
        watching = true;
        attachment = system.Attach(device, queue);
    }

    private bool Matches(uint item, string id)
    {
        try { return system.Uid(item) == id; }
        catch (CoreAudioException) { return false; }
    }

    private MacNative.SinkState Read()
    {
        MacNative.PaxSinkRead(queue, out var state);
        if ((state.Flags & MacNative.Gone) != 0)
            throw new InvalidOperationException("The audio device was removed or changed. Rescan and check routing.");
        if (state.Flags != 0)
            throw new InvalidOperationException("The device or speaker map changed. Rescan and check routing.");
        return state;
    }

    public void Start()
    {
        MacNative.PaxSinkWrite(queue, null, Capacity); // Silence.
        MacNative.PaxSinkMute(queue, 0);
        system.Start(device, attachment);
        started = true;
        // Some devices take a moment to run. Report ready only once the clock does.
        long opened = Stopwatch.GetTimestamp();
        MacNative.SinkState state;
        while ((state = Read()).Callbacks == 0)
        {
            if (Stopwatch.GetElapsedTime(opened).TotalSeconds > 2)
                throw new TimeoutException("The audio device did not start. Rescan and check routing.");
            if (command.WaitOne(2)) return; // The host decides whether this was a stop.
        }
        lastCycle = state.Callbacks;
        lastUnderrun = state.Underruns;
        lastProgress = Stopwatch.GetTimestamp();
    }

    public int WaitNext(out bool starved)
    {
        starved = false;
        while (true)
        {
            var state = Read();
            long now = Stopwatch.GetTimestamp();
            if (state.Callbacks != lastCycle) (lastCycle, lastProgress) = (state.Callbacks, now);
            else if (now - lastProgress > Stopwatch.Frequency / 2)
                throw new TimeoutException("The audio device stopped accepting samples. Rescan and check routing.");
            int free = Capacity - (int)state.Queued;
            if (free >= quantum)
            {
                starved = state.Underruns != lastUnderrun;
                lastUnderrun = state.Underruns;
                return free;
            }
            int wait = Math.Clamp((quantum - free) * 1_000 / Format.Rate, 1, 5);
            if (command.WaitOne(wait)) return 0;
        }
    }

    public void Submit(float[] packet, int frames, Func<bool> revoked)
    {
        if (frames < 0 || (long)frames * Format.Channels > packet.Length)
            throw new ArgumentOutOfRangeException(nameof(frames));
        int accepted;
        fixed (float* source = packet)
        {
            bool silent = revoked();
            if (silent) MacNative.PaxSinkMute(queue, 1);
            accepted = MacNative.PaxSinkWrite(queue, silent ? null : source, frames);
        }
        if (accepted != frames) throw new InvalidOperationException("Invalid audio device buffer state.");
    }

    public void Flush()
    {
        // Mute first. Nothing already queued is heard, even before the device
        // thread acknowledges that it has skipped the old frames.
        MacNative.PaxSinkMute(queue, 1);
        MacNative.PaxSinkDiscard(queue);
        long asked = Stopwatch.GetTimestamp();
        while (MacNative.PaxSinkDiscarded(queue) == 0)
        {
            Read();
            if (Stopwatch.GetElapsedTime(asked).TotalMilliseconds > 250)
                throw new TimeoutException("The audio device stopped accepting samples. Rescan and check routing.");
            Thread.Sleep(1);
        }
        MacNative.PaxSinkWrite(queue, null, Capacity);
        MacNative.PaxSinkMute(queue, 0);
        lastUnderrun = Read().Underruns; // The reset itself is not a dropout.
        lastProgress = Stopwatch.GetTimestamp();
    }

    public void Dispose()
    {
        if (queue == 0) return;
        MacNative.PaxSinkMute(queue, 1);
        try
        {
            if (started) system.Stop(device, attachment);
            if (watching) system.Watch(device, queue, false);
            if (attachment != 0) system.Detach(device, attachment);
        }
        finally
        {
            // A callback that is somehow still running keeps its (silent) block.
            for (int i = 0; i < 100 && MacNative.PaxSinkDestroy(queue) == 0; i++) Thread.Sleep(1);
            queue = 0;
        }
    }
}

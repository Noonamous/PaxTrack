using System.Runtime.InteropServices;
using PaxTrack;

/// <summary>
/// An in-memory CoreAudio. It owns devices that exist nowhere else and calls the
/// same compiled C callback a Mac would, with real AudioBufferList memory.
/// </summary>
internal sealed unsafe class SimulatedAudio : ICoreAudio
{
    internal sealed class Unit
    {
        public uint Item;
        public string Uid = "", Name = "";
        public bool Alive = true, Hidden, Float = true, ThrowOnRead;
        public int Owner = -1, Buffer = 480, Delay = 96;
        public double Rate = 48000;
        public int[] Streams = [2];
        public uint Mask;
        public OutputDevice Describe() => new(Uid, Name, Streams.Sum(), (int)Rate) { ChannelMask = Mask };
    }

    internal readonly List<Unit> Units = [];
    internal int Opened, Started, Stopped, Detached, Watching;
    internal bool FailAttach, FailStart, Frozen;
    internal ManualResetEventSlim? HoldAttach;
    private nint sink;
    private Unit? running;
    private readonly object clock = new();

    internal SimulatedAudio(params int[] streams) =>
        Units.Add(new Unit { Item = 41, Uid = "simulated:main", Name = "Test interface", Streams = streams });
    internal Unit Main => Units[0];
    internal OutputDevice Device => Main.Describe();
    internal AudioHost Host(RenderAudio render) => new(render, (device, command) => CoreAudioSink.Open(this, device, command));

    Unit Find(uint item) => Units.FirstOrDefault(u => u.Item == item) ?? throw new CoreAudioException(560947818, "find the device");
    public uint[] Devices() => Units.Select(u => u.Item).ToArray();
    public string Uid(uint d) => Find(d).ThrowOnRead ? throw new CoreAudioException(560947818, "read it") : Find(d).Uid;
    public string Name(uint d) => Find(d).Name;
    public bool Alive(uint d) => Find(d).Alive;
    public bool Hidden(uint d) => Find(d).Hidden;
    public int Owner(uint d) => Find(d).Owner;
    public double Rate(uint d) => Find(d).Rate;
    public int[] Streams(uint d) => Find(d).Streams;
    public bool FloatStreams(uint d) => Find(d).Float;
    public int BufferFrames(uint d) => Find(d).Buffer;
    public int DelayFrames(uint d) => Find(d).Delay;
    public uint SpeakerMask(uint d, int channels) => Find(d).Mask;

    public nint Attach(uint d, nint queue)
    {
        Opened++;
        HoldAttach?.Wait();
        if (FailAttach) throw new CoreAudioException(1852797029, "open the output"); // 'nope'
        sink = queue;
        return 7;
    }

    public void Detach(uint d, nint attachment) { lock (clock) { Detached++; sink = 0; } }
    public void Watch(uint d, nint queue, bool on) { Watching += on ? 1 : -1; if (on) sink = queue; }
    public void Start(uint d, nint attachment)
    {
        if (FailStart) throw new CoreAudioException(1937010544, "start the output"); // 'stop'
        Started++;
        lock (clock) running = Find(d);
        if (!Frozen) Pull(running.Buffer); // First device cycle.
    }
    public void Stop(uint d, nint attachment) { lock (clock) { Stopped++; running = null; } }

    /// <summary>One device cycle. Returns interleaved frames, whatever the stream layout.</summary>
    internal float[] Pull(int frames, int[]? layout = null)
    {
        lock (clock)
        {
            if (running == null || sink == 0) return [];
            int[] streams = layout ?? running.Streams;
            int total = streams.Sum();
            var parts = streams.Select(c => (nint)NativeMemory.Alloc((nuint)(c * frames * 4))).ToArray();
            byte* list = (byte*)NativeMemory.AllocZeroed((nuint)(8 + 16 * streams.Length));
            try
            {
                *(uint*)list = (uint)streams.Length;
                for (int i = 0; i < streams.Length; i++)
                {
                    // Dirty memory proves the callback clears what it does not fill.
                    new Span<float>((void*)parts[i], streams[i] * frames).Fill(9);
                    byte* record = list + 8 + i * 16;
                    *(uint*)record = (uint)streams[i];
                    *(uint*)(record + 4) = (uint)(streams[i] * frames * 4);
                    *(nint*)(record + 8) = parts[i];
                }
                var callback = (delegate* unmanaged[Cdecl]<uint, void*, void*, void*, void*, void*, nint, int>)MacNative.PaxOutputAddress();
                int status = callback(running.Item, null, null, null, list, null, sink);
                if (status != 0) throw new InvalidOperationException("Callback returned an error");
                var result = new float[total * frames];
                for (int i = 0, lane = 0; i < streams.Length; lane += streams[i++])
                    for (int f = 0; f < frames; f++)
                        for (int c = 0; c < streams[i]; c++)
                            result[f * total + lane + c] = ((float*)parts[i])[f * streams[i] + c];
                return result;
            }
            finally
            {
                foreach (nint p in parts) NativeMemory.Free((void*)p);
                NativeMemory.Free(list);
            }
        }
    }

    internal void Notify(string selector)
    {
        var address = stackalloc uint[3];
        address[0] = CoreAudio.Code(selector);
        address[1] = CoreAudio.Code("glob");
        address[2] = 0;
        var notice = (delegate* unmanaged[Cdecl]<uint, uint, void*, nint, int>)MacNative.PaxNoticeAddress();
        lock (clock) if (sink != 0) notice(Main.Item, 1, address, sink);
    }

    internal MacNative.SinkState State()
    {
        lock (clock)
        {
            if (sink == 0) return default;
            MacNative.PaxSinkRead(sink, out var state);
            return state;
        }
    }
}

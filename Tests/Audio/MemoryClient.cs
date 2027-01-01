using System.Buffers.Binary;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;
using static PaxTrack.WasapiAbi;

namespace PaxTrack;

// Only the test assembly includes this entry point. It never obtains a physical
// endpoint. The production stream setup, event wait, padding, write, reset and
// release logic run over this in-memory IClient and IWriter implementation.
internal sealed partial class WasapiSink
{
    internal static WasapiSink OpenMemory(OutputDevice selected, WaitHandle command, MemoryClient memory)
    {
        var sink = new WasapiSink(command) { client = memory };
        try
        {
            memory.OpenCount++;
            sink.ConfigureStream(selected, memory.Id, memory.Name);
            return sink;
        }
        catch
        {
            sink.Dispose();
            throw;
        }
    }
}

internal sealed class MemoryClient : IClient, IWriter, IDisposable
{
    internal string Id = "memory-output";
    internal string Name = "Test bus";
    internal const uint Capacity = 960;
    private readonly nint data = Marshal.AllocHGlobal(checked((int)Capacity * 32 * sizeof(float)));
    private readonly byte[] wire;
    private readonly int block;
    private EventWaitHandle? signal;
    private readonly AutoResetEvent delivered = new(false);
    private readonly int channels, rate;
    private readonly uint mask;
    private int owner;
    private uint pending, lastRequested, padding;
    private bool initialized, started;
    internal bool Invalidated, FailStart, FailReset, FailSubmit, FreezeWrite, FreezeOpen;
    internal readonly ManualResetEventSlim Waiting = new(false), Resume = new(false);
    internal int OpenCount, Starts, Stops, Resets, Silences, Writes, Initializes;
    internal byte[] Last = [];
    internal OutputDevice Device => new(Id, Name, channels, rate) { ChannelMask = mask };

    internal MemoryClient(int channels = 2, int rate = 48000, uint mask = 3,
                          int bits = 32, int valid = 32, int subtype = 3)
    {
        this.channels = channels;
        this.rate = rate;
        this.mask = mask;
        block = channels * (bits / 8);
        wire = Wire(channels, rate, mask, bits, valid, subtype);
    }

    internal static byte[] Wire(int channels, int rate, uint mask, int bits, int valid, int subtype)
    {
        var data = new byte[40];
        var stride = (ushort)(channels * (bits / 8));
        BinaryPrimitives.WriteUInt16LittleEndian(data, 0xfffe);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(2), (ushort)channels);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(4), rate);
        BinaryPrimitives.WriteInt32LittleEndian(data.AsSpan(8), rate * stride);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(12), stride);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(14), (ushort)bits);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(16), 22);
        BinaryPrimitives.WriteUInt16LittleEndian(data.AsSpan(18), (ushort)valid);
        BinaryPrimitives.WriteUInt32LittleEndian(data.AsSpan(20), mask);
        new Guid($"{subtype:X8}-0000-0010-8000-00AA00389B71").TryWriteBytes(data.AsSpan(24));
        return data;
    }

    private static void Check(bool ok)
    {
        if (!ok) throw new InvalidOperationException("Invalid simulated WASAPI operation.");
    }

    private void OnOwner()
    {
        int thread = Environment.CurrentManagedThreadId;
        if (owner == 0) owner = thread;
        Check(owner == thread);
    }

    internal void Ask(uint count)
    {
        Check(count <= Capacity);
        padding = Capacity - count;
        lastRequested = count;
        signal!.Set();
    }

    internal byte[] Pull(uint count)
    {
        Ask(count);
        if (!delivered.WaitOne(1500)) throw new TimeoutException("No packet from software endpoint.");
        return Last;
    }

    public int GetMixFormat(out nint result)
    {
        OnOwner();
        if (FreezeOpen)
        {
            Waiting.Set();
            Check(Resume.Wait(2500));
        }
        result = Marshal.AllocCoTaskMem(wire.Length);
        Marshal.Copy(wire, 0, result, wire.Length);
        return 0;
    }

    public int Initialize(int mode, uint flags, long duration, long period, nint format, nint sessionId)
    {
        OnOwner();
        Check(!initialized && mode == 0 && flags == 0x40000 && duration == 0 && period == 0);
        var copied = new byte[wire.Length];
        Marshal.Copy(format, copied, 0, copied.Length);
        Check(copied.SequenceEqual(wire));
        initialized = true;
        Initializes++;
        return 0;
    }

    public int GetBufferSize(out uint size)
    {
        OnOwner();
        Check(initialized);
        size = Capacity;
        return 0;
    }

    public int GetStreamLatency(out long duration)
    {
        OnOwner();
        Check(initialized);
        duration = 120000; // 12 ms
        return 0;
    }

    public int GetCurrentPadding(out uint count)
    {
        OnOwner();
        Check(started && pending == 0);
        count = padding;
        return Invalidated ? unchecked((int)0x88890004) : 0;
    }

    public int IsFormatSupported(int mode, nint format, out nint closest) => throw new NotSupportedException();
    public int GetDevicePeriod(out long standard, out long minimum) => throw new NotSupportedException();

    public int Start()
    {
        OnOwner();
        Check(initialized && !started && pending == 0 && Silences > Starts);
        if (FailStart) return unchecked((int)0x88890010);
        started = true;
        Starts++;
        return 0;
    }

    public int Stop()
    {
        OnOwner();
        Check(started && pending == 0);
        started = false;
        Stops++;
        return 0;
    }

    public int Reset()
    {
        OnOwner();
        Check(!started && pending == 0);
        Resets++;
        if (FailReset) return unchecked((int)0x88890004);
        return 0;
    }

    public int SetEventHandle(nint handle)
    {
        OnOwner();
        signal = new EventWaitHandle(false, EventResetMode.AutoReset)
        {
            SafeWaitHandle = new SafeWaitHandle(handle, ownsHandle: false)
        };
        return 0;
    }

    public int GetService(ref Guid iid, out IWriter writer)
    {
        OnOwner();
        Check(iid == typeof(IWriter).GUID);
        writer = this;
        return 0;
    }

    public int GetBuffer(uint count, out nint destination)
    {
        OnOwner();
        Check(pending == 0 && count <= Capacity && count > 0);
        Check(started ? count == lastRequested : count == Capacity);
        pending = count;
        if (started && FreezeWrite)
        {
            Waiting.Set();
            Check(Resume.Wait(2500));
        }
        destination = data;
        return 0;
    }

    public int ReleaseBuffer(uint count, uint flags)
    {
        OnOwner();
        Check(count == pending && flags is 0 or 2);
        pending = 0;
        if (flags == 2)
        {
            Silences++;
            return 0;
        }
        Check(started);
        if (FailSubmit) return unchecked((int)0x88890004);
        Last = new byte[count * block];
        Marshal.Copy(data, Last, 0, Last.Length);
        Writes++;
        delivered.Set();
        return 0;
    }

    public void Dispose()
    {
        signal?.Dispose();
        delivered.Dispose();
        Waiting.Dispose();
        Resume.Dispose();
        Marshal.FreeHGlobal(data);
    }
}

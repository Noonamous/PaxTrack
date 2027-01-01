using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Threading;
using static PaxTrack.WasapiAbi;

namespace PaxTrack;

/// <summary>
/// Event-driven shared rendering. Keep all operations, including COM release,
/// on the owner thread. Do not let Windows choose or substitute an endpoint.
/// </summary>
internal sealed partial class WasapiSink : IOutputSink
{
    private const uint Silent = 2;
    private const uint Callback = 0x40000;
    private readonly Apartment apartment = new();
    private readonly AutoResetEvent available = new(false);
    private readonly WaitHandle[] wait;
    private IClient client = null!;
    private IWriter writer = null!;
    private DeviceFormat encoding;
    private byte[] pcm = [];
    private bool started;
    private long lastDelivery;

    public OutputDevice Format { get; private set; } = null!;
    public int Capacity { get; private set; }
    public double LatencyMs { get; private set; }

    private WasapiSink(WaitHandle command) => wait = [command, available];

    internal static IReadOnlyList<OutputDevice> Enumerate()
    {
        var results = new List<OutputDevice>();
        using var apartment = new Apartment();
        var devices = CreateEnumerator();
        try
        {
            Check(devices.EnumAudioEndpoints(Render, Active, out var list));
            try
            {
                Check(list.GetCount(out uint count));
                for (uint index = 0; index < count; index++)
                {
                    try
                    {
                        Check(list.Item(index, out var endpoint));
                        try
                        {
                            CheckEndpoint(endpoint);
                            string id = Identifier(endpoint);
                            string name = FriendlyName(endpoint);
                            var client = Activate(endpoint);
                            try
                            {
                                // Query only. No Initialize, GetService or Start in discovery.
                                Check(client.GetMixFormat(out nint mix));
                                try { results.Add(DeviceFormat.Read(mix).Describe(id, name)); }
                                finally { Marshal.FreeCoTaskMem(mix); }
                            }
                            finally { Release(client); }
                        }
                        finally { Release(endpoint); }
                    }
                    catch (Exception ex) when (ex is COMException or NotSupportedException or InvalidCastException)
                    {
                        // One unsupported or disappearing item must not hide usable devices.
                    }
                }
            }
            finally { Release(list); }
        }
        finally { Release(devices); }
        results.Sort((a, b) =>
        {
            int name = StringComparer.CurrentCultureIgnoreCase.Compare(a.Name, b.Name);
            return name != 0 ? name : StringComparer.Ordinal.Compare(a.Id, b.Id);
        });
        return results.AsReadOnly();
    }

    private static void CheckEndpoint(IDevice device)
    {
        Check(device.GetState(out uint state));
        Check(((IEndpoint)device).GetDataFlow(out int flow));
        if (state != Active || flow != Render)
            throw new NotSupportedException("The selected output is no longer active. Rescan audio devices.");
    }

    internal static IOutputSink Open(OutputDevice selected, WaitHandle command)
    {
        var sink = new WasapiSink(command);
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
        var devices = CreateEnumerator();
        try
        {
            // The exact endpoint ID is used even if it is also the default.
            Check(devices.GetDevice(selected.Id, out var endpoint));
            try
            {
                CheckEndpoint(endpoint);
                string id = Identifier(endpoint);
                string name = FriendlyName(endpoint);
                client = Activate(endpoint);
                ConfigureStream(selected, id, name);
            }
            finally { Release(endpoint); }
        }
        finally { Release(devices); }

        // The host owns the render thread's scheduler registration for all sinks.
    }

    private void ConfigureStream(OutputDevice selected, string id, string name)
    {
        Check(client.GetMixFormat(out nint mix));
        try
        {
            encoding = DeviceFormat.Read(mix);
            Format = encoding.Describe(id, name);
            if (Format != selected)
                throw new InvalidOperationException("The device or speaker map changed. Rescan and check routing.");
            // For shared event-driven WASAPI, both periods must be zero.
            // Pass the unchanged native format. No automatic matrix or SRC.
            Check(client.Initialize(0, Callback, 0, 0, mix, 0));
        }
        finally { Marshal.FreeCoTaskMem(mix); }

        Check(client.GetBufferSize(out uint capacity));
        if (capacity == 0 || capacity > Format.Rate / 2)
            throw new NotSupportedException("The audio endpoint reported an unusable buffer.");
        Capacity = (int)capacity;
        Check(client.GetStreamLatency(out long maxLatency));
        LatencyMs = maxLatency / 10_000d;
        Check(client.SetEventHandle(available.SafeWaitHandle.DangerousGetHandle()));
        var iid = typeof(IWriter).GUID;
        Check(client.GetService(ref iid, out writer));
        if (!encoding.Float) pcm = new byte[Capacity * encoding.Channels * encoding.Bytes];
    }

    public void Start()
    {
        available.Reset();
        Check(writer.GetBuffer((uint)Capacity, out _));
        Check(writer.ReleaseBuffer((uint)Capacity, Silent));
        lastDelivery = Stopwatch.GetTimestamp();
        Check(client.Start());
        started = true;
    }

    public int WaitNext(out bool starved)
    {
        starved = false;
        int signal = WaitHandle.WaitAny(wait, 500);
        if (signal == 0) return 0;
        long gap = Stopwatch.GetTimestamp() - lastDelivery;
        if (signal == WaitHandle.WaitTimeout || gap > Stopwatch.Frequency / 2)
            throw new TimeoutException("The audio device stopped accepting samples. Rescan and check routing.");
        Check(client.GetCurrentPadding(out uint padding));
        if (padding > Capacity)
            throw new InvalidOperationException("Invalid audio device buffer state.");
        // Empty queues can be normal with very short buffers. Count an empty
        // queue only when an entire buffer duration plus 1 ms has elapsed.
        starved = padding == 0 && gap > Stopwatch.Frequency * ((double)Capacity / Format.Rate + 0.001);
        return Capacity - (int)padding;
    }

    public void Submit(float[] packet, int frames, Func<bool> revoked)
    {
        int samples = frames * Format.Channels;
        if (!encoding.Float) encoding.Pack(packet.AsSpan(0, samples), pcm);
        Check(writer.GetBuffer((uint)frames, out nint dst));
        uint flags = Silent;
        try
        {
            if (encoding.Float) Marshal.Copy(packet, 0, dst, samples);
            else Marshal.Copy(pcm, 0, dst, samples * encoding.Bytes);
            if (!revoked()) flags = 0;
        }
        finally { Check(writer.ReleaseBuffer((uint)frames, flags)); }
        lastDelivery = Stopwatch.GetTimestamp();
    }

    public void Flush()
    {
        Check(client.Stop());
        started = false;
        Check(client.Reset());
        Start();
    }

    public void Dispose()
    {
        try
        {
            if (started)
            {
                int stopped = client.Stop();
                if (stopped >= 0) Check(client.Reset());
                else Check(stopped);
            }
        }
        finally
        {
            Release(writer);
            Release(client);
            available.Dispose();
            apartment.Dispose();
        }
    }
}

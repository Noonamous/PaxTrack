using System;
using System.Runtime.InteropServices;

namespace PaxTrack;

// Windows API declarations only. Method order follows the COM vtables in
// mmdeviceapi.h, audioclient.h and propsys.h. No SDK headers are distributed.
internal static class WasapiAbi
{
    private static readonly Guid EnumeratorClass = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    internal const uint Active = 1, InProcess = 1;
    internal const int Render = 0;

    // Initialize the ambient apartment only if there isn't one. In particular
    // the device picker may run on WPF's existing single-threaded apartment.
    internal readonly struct Apartment : IDisposable
    {
        private readonly bool acquired;
        public Apartment()
        {
            int hr = CoInitializeEx(0, 0);
            acquired = hr >= 0;
            if (hr != unchecked((int)0x80010106)) Check(hr);
        }

        public void Dispose()
        {
            if (acquired) CoUninitialize();
        }
    }

    internal static void Check(int hr)
    {
        if (hr < 0) throw new COMException("Windows Core Audio rejected the request.", hr);
    }

    internal static IDevices CreateEnumerator()
    {
        var cls = EnumeratorClass;
        var iid = typeof(IDevices).GUID;
        Check(CoCreateInstance(ref cls, 0, InProcess, ref iid, out var devices));
        return devices;
    }

    internal static void Release(object? component)
    {
        if (component != null && Marshal.IsComObject(component)) Marshal.ReleaseComObject(component);
    }

    internal static string FriendlyName(IDevice endpoint)
    {
        Check(endpoint.OpenPropertyStore(0, out var store));
        try
        {
            var key = new PropertyKey
            {
                Format = new Guid("A45C254E-DF1C-4EFD-8020-67D146A850E0"),
                Number = 14
            };
            Check(store.GetValue(ref key, out var value));
            try
            {
                string? name = value.Kind == 31 ? Marshal.PtrToStringUni(value.Text)?.Trim() : null;
                return string.IsNullOrWhiteSpace(name)
                    ? throw new NotSupportedException("No endpoint name was supplied by Windows.")
                    : name;
            }
            finally { PropVariantClear(ref value); }
        }
        finally { Release(store); }
    }

    internal static string Identifier(IDevice endpoint)
    {
        Check(endpoint.GetId(out var id));
        try
        {
            return Marshal.PtrToStringUni(id) ??
                throw new NotSupportedException("The audio endpoint has no identifier.");
        }
        finally { Marshal.FreeCoTaskMem(id); }
    }

    internal static IClient Activate(IDevice endpoint)
    {
        var iid = typeof(IClient).GUID;
        Check(endpoint.Activate(ref iid, InProcess, 0, out var client));
        return client;
    }

    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    internal struct PropertyKey
    {
        internal Guid Format;
        internal uint Number;
    }

    [StructLayout(LayoutKind.Explicit, Size = 24)]
    internal struct PropertyValue
    {
        [FieldOffset(0)] internal ushort Kind;
        [FieldOffset(8)] internal nint Text;
    }

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IDevices
    {
        [PreserveSig] int EnumAudioEndpoints(int flow, uint state, out IDeviceList list);
        [PreserveSig] int GetDefaultAudioEndpoint(int flow, int role, out IDevice unused);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string id, out IDevice endpoint);
    }

    [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IDeviceList
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int Item(uint index, out IDevice endpoint);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IDevice
    {
        [PreserveSig] int Activate(ref Guid iid, uint context, nint parameters, out IClient client);
        [PreserveSig] int OpenPropertyStore(uint access, out IProperties properties);
        [PreserveSig] int GetId(out nint id);
        [PreserveSig] int GetState(out uint state);
    }

    [ComImport, Guid("1BE09788-6894-4089-8586-9A2A6C265AC5"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IEndpoint
    {
        [PreserveSig] int GetDataFlow(out int flow);
    }

    [ComImport, Guid("886D8EEB-8CF2-4446-8D02-CDBA1DBDCF99"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IProperties
    {
        [PreserveSig] int GetCount(out uint count);
        [PreserveSig] int GetAt(uint index, out PropertyKey key);
        [PreserveSig] int GetValue(ref PropertyKey key, out PropertyValue value);
    }

    [ComImport, Guid("1CB9AD4C-DBFA-4C32-B178-C2F568A703B2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IClient
    {
        [PreserveSig] int Initialize(int mode, uint flags, long duration, long period, nint format, nint sessionId);
        [PreserveSig] int GetBufferSize(out uint count);
        [PreserveSig] int GetStreamLatency(out long duration);
        [PreserveSig] int GetCurrentPadding(out uint count);
        [PreserveSig] int IsFormatSupported(int mode, nint format, out nint closest);
        [PreserveSig] int GetMixFormat(out nint format);
        [PreserveSig] int GetDevicePeriod(out long standard, out long minimum);
        [PreserveSig] int Start();
        [PreserveSig] int Stop();
        [PreserveSig] int Reset();
        [PreserveSig] int SetEventHandle(nint signal);
        [PreserveSig] int GetService(ref Guid iid, out IWriter writer);
    }

    [ComImport, Guid("F294ACFC-3146-4483-A7BF-ADDCA7C260E2"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    internal interface IWriter
    {
        [PreserveSig] int GetBuffer(uint count, out nint destination);
        [PreserveSig] int ReleaseBuffer(uint count, uint flags);
    }

    [DllImport("ole32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CoInitializeEx(nint reserved, uint flags);

    [DllImport("ole32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern void CoUninitialize();

    [DllImport("ole32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int CoCreateInstance(ref Guid cls, nint outer, uint context, ref Guid iid, out IDevices value);

    [DllImport("ole32.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static extern int PropVariantClear(ref PropertyValue value);

    [DllImport("avrt.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    internal static extern nint AvSetMmThreadCharacteristicsW(string taskName, ref uint index);

    [DllImport("avrt.dll", ExactSpelling = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    internal static extern bool AvRevertMmThreadCharacteristics(nint handle);
}

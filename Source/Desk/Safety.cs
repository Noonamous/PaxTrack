using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;

namespace PaxTrack;

internal sealed partial class Desk
{
    // Listen only to this application's Windows session. Never unlock a workstation
    // or change the machine's power policy. All wake paths require a new arm.
    [DllImport("wtsapi32.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern bool WTSRegisterSessionNotification(nint handle,uint flags);

    [DllImport("wtsapi32.dll",ExactSpelling=true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    static extern bool WTSUnRegisterSessionNotification(nint handle);

    static bool InterruptsOutput(int message,int value) => message switch
    {
        0x0218 => value is 4 or 6 or 7 or 18, // suspend and resume events
        0x02b1 => value is 2 or 4 or 6 or 7, // console or remote disconnect, logoff, lock
        0x0011 => true, // session shutdown requested
        _=>false
    };

    void ObserveWindowsSession()
    {
        var hwnd=new WindowInteropHelper(this).Handle;
        var source=HwndSource.FromHwnd(hwnd);
        if(source==null)return;
        bool registered=false;
        try{registered=WTSRegisterSessionNotification(hwnd,0);}
        catch(Exception ex)when(ex is DllNotFoundException or EntryPointNotFoundException){ }
        source.AddHook(Watch);
        Closed+=(_,_)=>{
            source.RemoveHook(Watch);
            if(registered)WTSUnRegisterSessionNotification(hwnd);
        };
        nint Watch(nint window,int message,nint value,nint extra,ref bool handled)
        {
            if(InterruptsOutput(message,unchecked((int)value)))SuspendRehearsal();
            return 0;
        }
    }

    void SuspendRehearsal()
    {
        if(!booted||closing||shutdown||panic)return;
        if(host.Armed||mix.Playing||stageSharing||stageWindow!=null||busy||HasOverlay)
            EmergencyStop("The Windows session changed. Check your device and reset in Outputs.");
        else {selectedDevice=null;devices=null;}
    }
}

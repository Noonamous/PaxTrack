// Window-scoped capture for the isolated, normal-launch test. Never read the desktop.
using System;
using System.Runtime.InteropServices;
using System.Text;

public static class PaxTrackWindowCheck
{
    [StructLayout(LayoutKind.Sequential)]
    struct Rect { public int Left, Top, Right, Bottom; }
    [DllImport("user32.dll",ExactSpelling=true)]
    static extern uint GetWindowThreadProcessId(IntPtr handle,out uint process);
    [DllImport("user32.dll",ExactSpelling=true)]
    static extern bool GetWindowRect(IntPtr handle,out Rect rectangle);
    [DllImport("user32.dll",ExactSpelling=true)]
    static extern bool PrintWindow(IntPtr handle, IntPtr destination, uint flags);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int GetWindowTextW(IntPtr handle,StringBuilder text,int limit);

    public static int[] Dimensions(IntPtr handle,int process)
    {
        uint owner;
        Rect area;
        var title=new StringBuilder(64);
        if(handle==IntPtr.Zero || process<=0 || GetWindowThreadProcessId(handle,out owner)==0 || owner!=process ||
           GetWindowTextW(handle,title,title.Capacity)==0 || title.ToString()!="PaxTrack" || !GetWindowRect(handle,out area))
            throw new InvalidOperationException("This is not the expected PaxTrack test window.");
        int width=area.Right-area.Left, height=area.Bottom-area.Top;
        if(width<400 || height<240 || width>8192 || height>8192)throw new InvalidOperationException("Unexpected window bounds.");
        return new[]{width,height};
    }
    public static bool Capture(IntPtr handle,int process,IntPtr destination)
    {
        Dimensions(handle,process);
        if(destination==IntPtr.Zero)throw new ArgumentException("Capture target unavailable.");
        return PrintWindow(handle,destination,2);
    }
}

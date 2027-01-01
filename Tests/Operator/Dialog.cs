// Narrow fallback for stock Windows file dialogs that expose no UIA patterns.
// Methods are limited to an Edit or a Button under the approved test window.
using System;
using System.Text;
using System.Runtime.InteropServices;

public static class PaxTrackDialogCheck
{
    [DllImport("user32.dll",ExactSpelling=true)]
    static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll",ExactSpelling=true)]
    static extern bool IsChild(IntPtr parent, IntPtr window);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern int GetClassNameW(IntPtr window, StringBuilder buffer, int length);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern IntPtr SendMessageTimeoutW(IntPtr handle,uint message,IntPtr unused,string text,
                                            uint flags,uint timeout,out IntPtr reply);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern IntPtr SendMessageTimeoutW(IntPtr handle,uint message,IntPtr size,StringBuilder value,
                                            uint flags,uint timeout,out IntPtr reply);
    [DllImport("user32.dll",CharSet=CharSet.Unicode,ExactSpelling=true)]
    static extern bool PostMessageW(IntPtr handle,uint message,IntPtr wParam,IntPtr lParam);

    static void Verify(IntPtr dialog,IntPtr handle,int process,string type)
    {
        uint d,c;
        GetWindowThreadProcessId(dialog,out d);
        GetWindowThreadProcessId(handle,out c);
        var name=new StringBuilder(100);
        if(process<=0 || d!=process || c!=process || !IsChild(dialog,handle) ||
           GetClassNameW(dialog,name,name.Capacity)==0 || name.ToString()!="#32770" ||
           GetClassNameW(handle,name,name.Capacity)==0 || name.ToString()!=type)
            throw new InvalidOperationException("This control is not part of the test file dialog.");
    }

    public static void SetFiles(IntPtr dialog,IntPtr editor,int process,string text)
    {
        Verify(dialog,editor,process,"Edit");
        IntPtr result;
        if(SendMessageTimeoutW(editor,0x000C,IntPtr.Zero,text,2,2000,out result)==IntPtr.Zero || result==IntPtr.Zero)
            throw new InvalidOperationException("The test file dialog rejected the selection.");
        var read=new StringBuilder(text.Length+4);
        if(SendMessageTimeoutW(editor,0x000D,(IntPtr)read.Capacity,read,2,2000,out result)==IntPtr.Zero || read.ToString()!=text)
            throw new InvalidOperationException("The file selection could not be confirmed.");
    }

    public static void Click(IntPtr dialog,IntPtr button,int process)
    {
        Verify(dialog,button,process,"Button");
        if(!PostMessageW(button,0x00F5,IntPtr.Zero,IntPtr.Zero))
            throw new InvalidOperationException("The test dialog button was unavailable.");
    }
}

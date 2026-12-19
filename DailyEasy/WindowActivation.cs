using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;

namespace DailyEasy;

// A message-only window exists even before the first Show() on login.
// Only a parameterless restore request crosses integrity levels.
internal static class WindowActivation
{
    static readonly nint MessageOnly = -3;
    static readonly uint Restore = RegisterWindowMessage("DailyEasy.Restore.91B9B1C1-EB7F-4523-AFC1-E533FC73A10C");
    static string Name(string? id) => (id ?? Commands.PipeName) + ".Restore";

    [DllImport("user32.dll", CharSet=CharSet.Unicode)]
    static extern uint RegisterWindowMessage(string name);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)]
    static extern nint FindWindowEx(nint parent, nint after, string? className, string title);
    [DllImport("user32.dll")]
    static extern bool ChangeWindowMessageFilterEx(nint hwnd,uint message,uint action,nint info);
    [DllImport("user32.dll")]
    static extern uint GetWindowThreadProcessId(nint hwnd,out uint pid);
    [DllImport("user32.dll")]
    static extern bool AllowSetForegroundWindow(uint pid);
    [DllImport("user32.dll", CharSet=CharSet.Unicode)]
    static extern bool PostMessage(nint hwnd,uint msg,nint wParam,nint lParam);

    internal static HwndSource Listen(Action show,string? id=null)
    {
        var source=new HwndSource(new HwndSourceParameters(Name(id))
        {
            ParentWindow=MessageOnly, WindowStyle=0, Width=0, Height=0
        });
        if (Restore==0) return source;
        bool pending=false;
        source.AddHook((nint hwnd,int msg,nint w,nint l,ref bool handled) =>
        {
            if (msg!=Restore || w!=0 || l!=0) return 0;
            handled=true;
            if (!pending)
            {
                pending=true;
                source.Dispatcher.BeginInvoke(DispatcherPriority.Normal, () =>
                {
                    pending=false;
                    if (!source.IsDisposed) show();
                });
            }
            return 0;
        });
        ChangeWindowMessageFilterEx(source.Handle,Restore,1,0);
        return source;
    }

    internal static bool Request(string? id=null)
    {
        if (Restore==0) return false;
        var hwnd=FindWindowEx(MessageOnly,0,null,Name(id));
        if (hwnd==0 || GetWindowThreadProcessId(hwnd,out var pid)==0) return false;
        AllowSetForegroundWindow(pid);
        return PostMessage(hwnd,Restore,0,0);
    }
}

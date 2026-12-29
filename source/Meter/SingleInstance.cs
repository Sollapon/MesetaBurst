using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Threading;
namespace MesetaOverlayProbe;
internal sealed class SingleInstance:IDisposable
{
    readonly Mutex gate;
    SingleInstance(Mutex mutex)=>gate=mutex;
    internal static SingleInstance? Enter(){
        string user=WindowsIdentity.GetCurrent().User!.Value;
        var mutex=new Mutex(true,@"Global\MesetaMeter.Product."+user,out bool created);
        if(!created){FocusOther(["MesetaBurst"]);mutex.Dispose();return null;}
        if(FocusOther(["MesetaMeter"])){mutex.ReleaseMutex();mutex.Dispose();return null;}
        return new(mutex);
    }
    static bool FocusOther(string[] names){
        using var self=Process.GetCurrentProcess();
        foreach(var name in names)foreach(var process in Process.GetProcessesByName(name))using(process){
            try{
                if(process.Id==self.Id||process.SessionId!=self.SessionId)continue;
                // Keep the user's current measurement untouched; just raise its main window.
                var hwnd=process.MainWindowHandle;
                if(hwnd!=0){if(IsIconic(hwnd))ShowWindowAsync(hwnd,9);SetForegroundWindow(hwnd);}
                return true;
            }catch(InvalidOperationException){ }
        }
        return false;
    }
    bool disposed;
    public void Dispose(){if(disposed)return;disposed=true;gate.ReleaseMutex();gate.Dispose();}
    [DllImport("user32.dll")]static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")]static extern bool ShowWindowAsync(nint hwnd,int command);
    [DllImport("user32.dll")]static extern bool SetForegroundWindow(nint hwnd);
}

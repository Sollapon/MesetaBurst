using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using static MesetaOverlayProbe.Preferences;
namespace MesetaOverlayProbe;

internal static class Placement
{
    [StructLayout(LayoutKind.Sequential)]
    struct Bounds {
        public int Left,Top,Right,Bottom;
        public readonly Pixels Rect=>new(Left,Top,Right,Bottom);
    }
    [StructLayout(LayoutKind.Sequential,CharSet=CharSet.Unicode)]
    struct Monitor {
        public int Size;
        public Bounds Display,Work;
        public int Flags;
        [MarshalAs(UnmanagedType.ByValTStr,SizeConst=32)] public string Device;
    }
    [StructLayout(LayoutKind.Sequential)]
    struct WindowPlacement {
        public int Size,Flags,Show,MinX,MinY,MaxX,MaxY;
        public Bounds Normal;
    }
    delegate bool MonitorCallback(nint monitor,nint dc,nint bounds,nint data);
    [DllImport("user32.dll")]static extern bool EnumDisplayMonitors(nint dc,nint clip,MonitorCallback callback,nint data);
    [DllImport("user32.dll")]static extern nint MonitorFromRect(ref Bounds rect,uint mode);
    [DllImport("user32.dll",EntryPoint="GetMonitorInfoW")]static extern bool GetMonitorInfo(nint monitor,ref Monitor info);
    [DllImport("user32.dll")]static extern bool GetWindowPlacement(nint hwnd,ref WindowPlacement placement);
    [DllImport("shcore.dll")]static extern int GetDpiForMonitor(nint monitor,int type,out uint x,out uint y);
    [DllImport("user32.dll")]static extern bool SetWindowPos(nint hwnd,nint after,int x,int y,int w,int h,uint flags);
    const uint NoSize=1,NoMove=2,NoZOrder=4,NoActivate=16;
    static MonitorInfo? Screen(nint handle){
        var info=new Monitor{Size=Marshal.SizeOf<Monitor>()};
        if(!GetMonitorInfo(handle,ref info) || !info.Work.Rect.Valid)return null;
        // Effective DPI for a PerMonitorV2 process. DSR changes resolution independently.
        if(GetDpiForMonitor(handle,0,out uint x,out uint y)!=0 || x==0 || y==0)return null;
        return new(info.Device,info.Display.Rect,info.Work.Rect,x,y);
    }
    static List<MonitorInfo> Screens(){
        var screens=new List<MonitorInfo>();
        EnumDisplayMonitors(0,0,(handle,_,_,_)=>{
            if(Screen(handle) is {} screen)screens.Add(screen);
            return true;
        },0);
        return screens;
    }

    internal static void InitializeMain(Window window,Preferences prefs){
        if(prefs.MainWidth is >0 && prefs.MainHeight is >0){
            window.Width=prefs.MainWidth.Value;window.Height=prefs.MainHeight.Value;
        }
        if(prefs.MainWindowPixels==null && (prefs.MainLeft==null || prefs.MainTop==null))return;
        window.WindowStartupLocation=WindowStartupLocation.Manual;
        var target=MainPlacement.Restore(prefs,Screens(),window.Width,window.Height);
        if(!target.Valid){
            if(prefs.MainLeft is double x && prefs.MainTop is double y){window.Left=x;window.Top=y;}
            return;
        }
        void Apply(){
            var hwnd=new WindowInteropHelper(window).Handle;
            if(NativeWindow.GetWindowRect(hwnd,out var r) && r.Left==target.Left && r.Top==target.Top &&
               r.Right==target.Right && r.Bottom==target.Bottom)return;
            SetWindowPos(hwnd,0,target.Left,target.Top,target.Width,target.Height,NoZOrder|NoActivate);
        }
        // Native placement before first paint. A cross-DPI move can trigger a WPF
        // suggested rectangle, so reconcile once after that layout and before backup.
        window.SourceInitialized+=(_,_)=>Apply();
        window.Loaded+=(_,_)=>Apply();
    }

    internal static void SaveMain(Window window,Preferences prefs){
        var hwnd=new WindowInteropHelper(window).Handle;
        bool normal=window.WindowState==WindowState.Normal;
        Bounds rect;
        if(normal && NativeWindow.GetWindowRect(hwnd,out var r)){
            rect=new(){Left=r.Left,Top=r.Top,Right=r.Right,Bottom=r.Bottom};
        }else{
            // Never record a maximized surface or the minimized sentinel at -32000.
            var placement=new WindowPlacement{Size=Marshal.SizeOf<WindowPlacement>()};
            if(!GetWindowPlacement(hwnd,ref placement))return;
            rect=placement.Normal;
            normal=false;
        }
        if(!rect.Rect.Valid || Screen(MonitorFromRect(ref rect,2)) is not {} monitor)return;
        if(!normal){
            // WINDOWPLACEMENT.rcNormalPosition for a non-tool window is in workspace coordinates.
            int dx=monitor.Work.Left-monitor.Display.Left,dy=monitor.Work.Top-monitor.Display.Top;
            rect.Left+=dx;rect.Right+=dx;rect.Top+=dy;rect.Bottom+=dy;
        }
        MainPlacement.Save(prefs,rect.Rect,monitor);
    }

    internal static void ResetSize(Window w){
        var hwnd=new WindowInteropHelper(w).Handle;
        w.WindowState=WindowState.Normal;
        if(!NativeWindow.GetWindowRect(hwnd,out var bounds))return;
        var rect=new Bounds{Left=bounds.Left,Top=bounds.Top,Right=bounds.Right,Bottom=bounds.Bottom};
        var info=new Monitor{Size=Marshal.SizeOf<Monitor>()};
        if(!GetMonitorInfo(MonitorFromRect(ref rect,2),ref info))return;
        var dpi=VisualTreeHelper.GetDpi(w);var work=info.Work;
        int width=Math.Min(work.Right-work.Left,(int)Math.Round(744*dpi.DpiScaleX));
        int height=Math.Min(work.Bottom-work.Top,(int)Math.Round(994*dpi.DpiScaleY));
        SetWindowPos(hwnd,0,0,0,width,height,NoMove|NoZOrder|NoActivate);
    }
    internal static void KeepGrip(Window window,FrameworkElement grip){
        if(!window.IsVisible||!grip.IsLoaded||grip.ActualWidth<1||grip.ActualHeight<1)return;
        var top=grip.PointToScreen(new Point(0,0));var bottom=grip.PointToScreen(new Point(grip.ActualWidth,grip.ActualHeight));
        var chrome=System.Windows.Shell.WindowChrome.GetWindowChrome(window);
        if(chrome!=null){
            if(window.WindowState!=WindowState.Normal)return;
            // The entire caption above/below the brand text can drag, excluding the
            // resize border and the four right-docked caption buttons.
            var edge=chrome.ResizeBorderThickness;
            var usable=window.PointToScreen(new Point(edge.Left,edge.Top));
            top=new Point(Math.Max(top.X,usable.X),usable.Y);
            bottom=new Point(bottom.X,window.PointToScreen(new Point(0,edge.Top+chrome.CaptionHeight)).Y);
        }
        var rect=new Bounds{Left=(int)top.X,Top=(int)top.Y,Right=(int)Math.Ceiling(bottom.X),Bottom=(int)Math.Ceiling(bottom.Y)};
        int dx,dy;
        if(chrome!=null){
            (dx,dy)=MainPlacement.GripShift(rect.Rect,Screens());
        }else{
            // Overlay: retain the existing nearest-monitor handle recovery.
            var info=new Monitor{Size=Marshal.SizeOf<Monitor>()};
            if(!GetMonitorInfo(MonitorFromRect(ref rect,2),ref info))return;
            var work=info.Work;
            dx=LayoutRules.GripShift(rect.Left,rect.Right,work.Left,work.Right);
            dy=LayoutRules.GripShift(rect.Top,rect.Bottom,work.Top,work.Bottom);
        }
        if(dx==0&&dy==0)return;
        var hwnd=new WindowInteropHelper(window).Handle;
        if(NativeWindow.GetWindowRect(hwnd,out var position))
            SetWindowPos(hwnd,0,position.Left+dx,position.Top+dy,0,0,NoSize|NoZOrder|NoActivate);
    }
}

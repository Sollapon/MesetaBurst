using System.Windows;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
namespace MesetaOverlayProbe;

// Only this separate, non-activating HWND accepts mouse input.
internal sealed class DragGrip:Window
{
    readonly OverlayWindow owner;
    PixelPoint? start;
    PixelRect origin;
    internal DragGrip(OverlayWindow owner,Action finished){
        this.owner=owner;Width=Height=16;Owner=owner;Title="オーバーレイの移動";
        WindowStyle=WindowStyle.None;ResizeMode=ResizeMode.NoResize;ShowActivated=false;ShowInTaskbar=false;
        AllowsTransparency=true;Background=new SolidColorBrush(Color.FromArgb(1,0,0,0));Topmost=true;Focusable=false;Cursor=Cursors.SizeAll;
        SourceInitialized+=(_,_)=>{var hwnd=new WindowInteropHelper(this).Handle;
            NativeWindow.SetOverlayStyles(hwnd,true);
            HwndSource.FromHwnd(hwnd)?.AddHook((nint h,int msg,nint w,nint l,ref bool handled)=>{if(msg==0x21){handled=true;return 3;}return 0;});};
        MouseLeftButtonDown+=(_,e)=>{if(NativeWindow.TryGetCursor(out var cursor)&&NativeWindow.GetWindowRect(owner.Handle,out origin)&&CaptureMouse()){start=cursor;e.Handled=true;}};
        MouseMove+=(_,_)=>{if(start is {} p&&NativeWindow.TryGetCursor(out var now))NativeWindow.MoveOverlay(owner.Handle,origin.Left+now.X-p.X,origin.Top+now.Y-p.Y);};
        MouseLeftButtonUp+=(_,_)=>ReleaseMouseCapture();LostMouseCapture+=(_,_)=>{if(start.HasValue){start=null;finished();}};
    }
    internal void Align(FrameworkElement target){
        if(!owner.IsVisible||!target.IsLoaded)return;
        var top=target.PointToScreen(new Point(0,0));var end=target.PointToScreen(new Point(target.ActualWidth,target.ActualHeight));
        var matrix=PresentationSource.FromVisual(owner)!.CompositionTarget.TransformFromDevice;
        var p=matrix.Transform(top);var q=matrix.Transform(end);
        Left=p.X;Top=p.Y;Width=Math.Max(1,q.X-p.X);Height=Math.Max(1,q.Y-p.Y);
    }
}

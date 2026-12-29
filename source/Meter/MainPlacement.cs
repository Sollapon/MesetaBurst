using static MesetaOverlayProbe.Preferences;

namespace MesetaOverlayProbe;

// PerMonitorV2 desktop coordinates are signed physical pixels. Only offsets relative to
// a work area may be scaled when that monitor changes DPI, never its desktop origin.
internal static class MainPlacement
{
    internal static void Save(Preferences prefs,Pixels rect,MonitorInfo monitor){
        prefs.MainWindowPixels=new(rect,monitor);
        prefs.MainLeft=rect.Left*96d/monitor.DpiX;
        prefs.MainTop=rect.Top*96d/monitor.DpiY;
        prefs.MainWidth=rect.Width*96d/monitor.DpiX;
        prefs.MainHeight=rect.Height*96d/monitor.DpiY;
    }

    static Pixels Scaled(double left,double top,double width,double height){
        if(!double.IsFinite(left+top+width+height) || left<int.MinValue || top<int.MinValue ||
           width<1 || height<1 || width>int.MaxValue || height>int.MaxValue ||
           left+width>int.MaxValue-1d || top+height>int.MaxValue-1d)return default;
        int x=(int)Math.Round(left),y=(int)Math.Round(top);
        return new(x,y,x+(int)Math.Round(width),y+(int)Math.Round(height));
    }

    internal static Pixels Restore(Preferences prefs,IReadOnlyList<MonitorInfo> screens,double width,double height){
        if(prefs.MainWindowPixels is {Window.Valid:true,Monitor:var old} saved &&
           old.Work.Valid && old.DpiX>0 && old.DpiY>0 && !string.IsNullOrEmpty(old.Device)){
            var bounds=saved.Window;
            foreach(var now in screens){
                if(!string.Equals(now.Device,old.Device,StringComparison.OrdinalIgnoreCase))continue;
                double x=now.DpiX/(double)old.DpiX, y=now.DpiY/(double)old.DpiY;
                var rect=Scaled(now.Work.Left+((double)bounds.Left-old.Work.Left)*x,
                                now.Work.Top+((double)bounds.Top-old.Work.Top)*y,
                                bounds.Width*x,bounds.Height*y);
                return rect.Valid?rect:bounds;
            }
            // Disconnected monitor. A spanning window can still have a usable title.
            // Test the actual draggable area after layout before moving anything.
            return bounds;
        }
        if(prefs.MainLeft is not double left || prefs.MainTop is not double top)return default;
        // Older settings have only desktop DIP. Try each monitor's own transform and
        // prefer the one containing the largest fraction of the reconstructed window.
        double best=-1;
        Pixels result=default;
        foreach(var screen in screens){
            double x=screen.DpiX/96d,y=screen.DpiY/96d;
            var rect=Scaled(left*x,top*y,width*x,height*y);
            if(!rect.Valid)continue;
            var work=screen.Work;
            double coverage=Math.Max(0d,(double)Math.Min(rect.Right,work.Right)-Math.Max(rect.Left,work.Left))/rect.Width
                          * Math.Max(0d,(double)Math.Min(rect.Bottom,work.Bottom)-Math.Max(rect.Top,work.Top))/rect.Height;
            if(coverage>best){best=coverage;result=rect;}
        }
        return result;
    }

    internal static (int X,int Y) GripShift(Pixels grip,IReadOnlyList<MonitorInfo> screens){
        double best=double.PositiveInfinity;
        (int X,int Y) shift=default;
        foreach(var screen in screens){
            var work=screen.Work;
            int dx=LayoutRules.GripShift(grip.Left,grip.Right,work.Left,work.Right);
            int dy=LayoutRules.GripShift(grip.Top,grip.Bottom,work.Top,work.Bottom);
            if(dx==0 && dy==0)return default;
            double distance=(double)dx*dx+(double)dy*dy;
            if(distance<best){best=distance;shift=(dx,dy);}
        }
        return shift;
    }
}

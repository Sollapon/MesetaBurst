using System.IO;
using System.Drawing;
using System.Runtime.InteropServices;
using Meseta.Measurement;
namespace MesetaOverlayProbe;
internal sealed class Capture:IDisposable
{
    private readonly NgsWindowSelection chooser=new();
    private readonly GaugeReader gauge=new();
    private readonly NoticeReader notice=new();
    private WgcReadback? wgc;
    private WindowTarget? target;
    bool suspended;
    void CheckSize(long at,LiveSession? session){
        if(wgc==null || generation==wgc.Generation)return;
        generation=wgc.Generation;
        session?.BeginGeneration(at,generation);
        Recognized=false;
    }
    private void Missing(long at,LiveSession? session,string why)
    {
        Recognized=false;
        if(session==null)return;
        session.Frame(at,default,default,false);
    }
    internal bool Recognized {get;private set;}
    private long generation,search,floor;
    internal void BeginSession(long start){
        floor=start;search=0;Recognized=false;
    }
    private WindowTarget? displayTarget;
    internal bool GameConnected => displayTarget is not null && NativeWindow.IsSameTarget(displayTarget);
    internal bool GameWindowShown => displayTarget is not null && NativeWindow.IsSameTarget(displayTarget)
        && NativeWindow.IsWindowVisible(displayTarget.Handle) && !NativeWindow.IsIconic(displayTarget.Handle);
    internal string State{get;private set;}="NGS待機";
    [DllImport("dwmapi.dll",ExactSpelling=true)] private static extern int DwmGetWindowAttribute(nint handle,uint attribute,out PixelRect rect,uint bytes);
    private static Rectangle Rect(PixelRect p)=>Rectangle.FromLTRB(p.Left,p.Top,p.Right,p.Bottom);
    private static CaptureRegion Region(Rectangle r)=>new(r.X,r.Y,r.Width,r.Height);
    internal void Poll(long now,LiveSession? session,Func<long,long> timestamp)
    {
        try
        {
            if(wgc!=null&&!NativeWindow.IsSameTarget(target!))throw new IOException("対象ウィンドウ終了");
            if(wgc==null)
            {
                if(now<search){Missing(now,session,"ngs_unavailable");return;}search=now+1_000_000_000;
                var found=chooser.Observe(NativeWindow.EnumerateNgsCandidates());
                if(found.Target==null){Missing(now,session,"ngs_unavailable");return;}
                displayTarget=target=found.Target;wgc=new(target.Handle);generation=wgc.Generation;suspended=false;Recognized=false;State="NGS接続";
            }
            if(NativeWindow.IsIconic(target!.Handle)||!NativeWindow.TryGetClientBounds(target.Handle,out var client)||!NativeWindow.GetWindowRect(target.Handle,out var outer))
            {suspended=true;Missing(now,session,"window_bounds_or_minimized");return;}
            if(suspended){suspended=false;wgc.Resume();CheckSize(now,session);Missing(now,session,"resume_drain");return;}
            if(DwmGetWindowAttribute(target.Handle,9,out var dwm,(uint)Marshal.SizeOf<PixelRect>())<0)dwm=default;
            var frame=CaptureGeometry.Resolve(new Size(wgc.Width,wgc.Height),Rect(client),Rect(dwm),Rect(outer));
            var pair=frame.HasValue?CaptureGeometry.Regions(frame.Value.Client):null;
            if(pair==null){wgc.PollSize();CheckSize(now,session);Missing(now,session,"roi_unavailable");return;}
            var result=wgc.TryRead(CaptureMethod.Regions,[Region(pair.Value.Gauge),Region(pair.Value.Notice)],(m,g,gp,n,np)=>{
                long at=timestamp(m.Monotonic100ns);
                if(m.Generation!=wgc.Generation||m.Generation<generation||at<floor)return;
                CheckSize(at,session);
                if(session==null)return;
                var o=gauge.Observe(gp,g.Width,g.Height,g.Width*4);
                var notification=notice.Observe(np,n.Width,n.Height,n.Width*4);
                var decision=session.CapturedFrame(at,m.Generation,o,notification);
                if(decision==null)return;
                Recognized=session.LastGauge.Valid;
            });
            if(result==null){CheckSize(now,session);Missing(now,session,"no_frame");}
        }
        catch(Exception e)
        {
            Recognized=false;session?.Disconnect(now);Dispose();chooser.Reset();target=null;search=now+1_000_000_000;State="再接続待機 "+e.Message;
        }
    }
    public void Dispose(){wgc?.Dispose();wgc=null;}
}

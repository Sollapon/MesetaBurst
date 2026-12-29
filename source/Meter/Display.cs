using System.Windows;
using System.Windows.Media;
using Meseta.Measurement;

namespace MesetaOverlayProbe;

internal class Preferences : System.Text.Json.Serialization.IJsonOnDeserialized, System.Text.Json.Serialization.IJsonOnSerializing
{
    void System.Text.Json.Serialization.IJsonOnDeserialized.OnDeserialized()=>PairChart();
    void System.Text.Json.Serialization.IJsonOnSerializing.OnSerializing()=>PairChart();
    void PairChart(){
        if(Visible is {Length:7})Visible[4]=Visible[5]=Visible[4]||Visible[5];
    }
    internal bool Chart=>Visible[4]||Visible[5];
    internal int VisibleItems=>Visible.Take(4).Count(v=>v)+(Chart?1:0)+(Visible[6]?1:0)+(HistoryVisible?1:0);
    internal bool Shown(int key)=>key switch {7=>HistoryVisible,4 or 5=>Chart,_=>Visible[key]};
    internal bool CanToggle(int key)=>!Shown(key)||VisibleItems>1;
    internal bool Toggle(int key){
        if(!CanToggle(key))return false;
        if(key==7)HistoryVisible=!HistoryVisible;
        else if(key is 4 or 5)Visible[4]=Visible[5]=!Chart;
        else Visible[key]=!Visible[key];
        return true;
    }
    internal bool ChangeRows(int delta){
        if(!HistoryVisible||Rows+delta is <1 or >10)return false;
        Rows+=delta;return true;
    }
    internal void DefaultItems(){Array.Fill(Visible,true);HistoryVisible=true;Rows=2;}
    public bool AutoBackup {get;set;}=true;
    public bool Enabled {get;set;}=true;

    public bool Pinned {get;set;}
    public bool Prompt {get;set;}
    public bool BoostNotifications {get;set;}=true;
    public bool NotifyMeseta {get;set;}=true;
    public bool NotifyRare {get;set;}=true;
    public bool Diagnostics {get;set;}
    public long Threshold {get;set;}=1000;
    public double? MainWidth {get;set;}
    public double? MainHeight {get;set;}
    public double? MainLeft {get;set;}
    public double? MainTop {get;set;}
    // MainLeft/Top/Width/Height stay in DIP for older backups. New saves also carry
    // the native normal rectangle and the coordinate system of its owning monitor.
    public readonly record struct Pixels(int Left,int Top,int Right,int Bottom){
        internal int Width=>Right-Left;
        internal int Height=>Bottom-Top;
        internal bool Valid=>Right>Left&&Bottom>Top&&Width>0&&Height>0;
    }
    public readonly record struct MonitorInfo(string? Device,Pixels Display,Pixels Work,uint DpiX,uint DpiY);
    public sealed record MainPosition(Pixels Window,MonitorInfo Monitor);
    public MainPosition? MainWindowPixels {get;set;}
    public double Left {get;set;}=SystemParameters.WorkArea.Right-350;
    public double Top {get;set;}=SystemParameters.WorkArea.Top+16;
    public double Scale {get;set;}=1;
    public bool HistoryVisible {get;set;}=true;
    public int Rows {get;set;}=2;
    public bool[] Visible {get;set;}=[true,true,true,true,true,true,true];
    public string[] Colors {get;set;}=["#9DAEC2","#526477","#FFE34D"];
    public Dictionary<string,int[]> Fields {get;set;}=InitialFields();
    internal static readonly HashSet<string> BuiltInAreas=new(InitialFields().Keys);
    static Dictionary<string,int[]> InitialFields(){
        var fields=new Dictionary<string,int[]>();
        foreach(var (names,max) in new[]{("マグナス山|ヴァンフォード研究所跡",6),("レゾルの森|リテム・エルノザ|マクアド下層|ベルガナ遺跡|ロストセントラル",5),("デクストベース|ノイゼンプラント",2),("異界戦線：砂漠エリア西部",1),("異界戦線：凍土エリア峡江部",0)})
            foreach(string name in names.Split('|'))fields[name]=Enumerable.Range(1,max).ToArray();
        return fields;
    }
}
internal static class BurstStyle
{
    internal static readonly Brush FColor=new SolidColorBrush(Color.FromRgb(0x93,0x65,0xED));
    internal static (string Label,Brush Color) Attribute(BurstRecord b){
        var a=b.Attributes;
        if(a.Conflict||a.EncoreConflict||a.F is not ("yes" or "no")||a.Encore is not ("yes" or "no")){
            string confirmed=a.F=="yes"&&!a.Conflict?"F・":a.Encore=="yes"&&!a.EncoreConflict?"アンコール・":"";
            return (confirmed+"属性不明",Brushes.Silver);
        }
        return (a.F,a.Encore) switch {("yes","yes")=>("F＋アンコール",Brushes.Violet),("yes",_)=>("F",FColor),(_,"yes")=>("アンコール",Brushes.Turquoise),_=>("通常",Brushes.CornflowerBlue)};
    }
    internal static string Participation(Checkpoint s,BurstRecord b)=>SessionExport.Participation(s,b);
    internal static string Row(Checkpoint s,BurstRecord b)=>$"{Attribute(b).Label}　{Participation(s,b)}　{b.Amount.Farming:N0}　{b.KnownNs/1e9:0.#}秒";
}
internal sealed partial class TrendChart:FrameworkElement
{
    internal bool FullPeriod{get;init;}
    Checkpoint? state;
    internal Brush BurstBrush {get;set;}=Brushes.MediumSeaGreen;
    internal Brush NormalBrush {get;set;}=Brushes.SlateGray;
    bool bars=true,line=true;
    readonly bool utilization;
    public TrendChart(bool utilization=false){this.utilization=utilization;IsVisibleChanged+=(_,_)=>{if(IsVisible)InvalidateVisual();};Height=utilization?14:75;MinWidth=240;Margin=new Thickness(0,3,0,3);}
    public void Update(Checkpoint? value,bool showBars=true,bool showLine=true){
        state=value;bars=showBars;line=showLine;if(IsVisible)InvalidateVisual();
    }
    protected override void OnRender(DrawingContext d){
        var s=state;double w=ActualWidth,h=ActualHeight;
        if(w<=0||h<=0||(utilization&&h<=5))return;
        d.DrawRectangle(utilization?NormalBrush:Plot,null,new Rect(0,0,w,utilization?h-5:h));
        if(s==null||s.Elapsed<=0)return;
        long span=FullPeriod?s.Elapsed:Math.Min(s.Elapsed,60*ProductMetrics.Minute),from=s.End-span;
        if(utilization){
            double burst=w*ProductMetrics.Duty(s);
            d.DrawRectangle(BurstBrush,null,new Rect(0,0,burst,h-5));
            
            var color=((SolidColorBrush)(burst>=w/2?BurstBrush:NormalBrush)).Color;
            byte Shift(byte channel)=> (byte)(.3*color.R+.59*color.G+.11*color.B>128?channel*.5:channel+(255-channel)*.5);
            var guide=new SolidColorBrush(Color.FromRgb(Shift(color.R),Shift(color.G),Shift(color.B))){Opacity=.55};
            d.DrawLine(new Pen(guide,1){DashStyle=new DashStyle(new double[]{3,3},0)},new Point(w/2,0),new Point(w/2,h-5));
            var marker=new StreamGeometry();using(var g=marker.Open()){g.BeginFigure(new(w/2,h-5),true,true);g.LineTo(new(w/2-4,h),true,false);g.LineTo(new(w/2+4,h),true,false);}
            d.DrawGeometry(new SolidColorBrush(Color.FromRgb(157,174,194)),null,marker);return;
        }
        span=FullPeriod?Math.Min(s.Elapsed,180*ProductMetrics.Minute):60*ProductMetrics.Minute;
        from=FullPeriod?s.Start+Math.Clamp(OffsetNs,0,s.Elapsed-span):s.End-span;
        var visible=s.Bursts.Where(b=>FullPeriod||(b.End??s.End)>=from).ToArray();
        var points=line?ProductMetrics.Trend(s,FullPeriod).ToArray():[];
        double maximum=visible.Select(b=>(double)b.Amount.Farming).DefaultIfEmpty().Max(),rate=points.Select(p=>p.Rate).Where(double.IsFinite).DefaultIfEmpty(double.NaN).Max();
        if(Axes){double left=AxisLeft,top=10;w=PlotWidth;h=Math.Max(1,h-top-20);DrawAxes(d,left,top,w,h,maximum,rate,(from-s.Start)/(double)ProductMetrics.Minute,span/(double)ProductMetrics.Minute);d.PushTransform(new TranslateTransform(left,top));d.PushClip(new RectangleGeometry(new Rect(0,0,w,h)));}
        double X(long t)=>(double)(t-from)/span*w;
        double max=Math.Max(1,maximum);
        if(bars)foreach(var b in visible){
            if(b.Start>=from+span)continue;
            var color=BurstStyle.Attribute(b).Color;
            double height=Math.Max(0,b.Amount.Farming/max*(h-2));
            var bar=ProductMetrics.Bar(b.Start,b.End??s.End,s.Current==b.Id,IncomeCorrections.Eligible(s,b,3)?b.NominalClass:null,b.KnownNs,from,span,w,VisualTreeHelper.GetDpi(this).DpiScaleX);
            if(bar.Width<=0)continue;
            double x=bar.X,width=bar.Width;
            var rect=new Rect(x,h-height,width,height);
            if(s.Current!=b.Id && IncomeCorrections.Eligible(s,b,3))d.DrawRectangle(color,null,rect);
            else{
                double t=Math.Min(1.5,Math.Min(width,height)/2);
                if(t<=0)continue;
                var inner=new Rect(x+t,h-height+t,Math.Max(0,width-2*t),Math.Max(0,height-2*t));
                var outline=new CombinedGeometry(GeometryCombineMode.Exclude,new RectangleGeometry(rect),new RectangleGeometry(inner));
                d.DrawGeometry(color,null,outline);
            }
        }
        if(line){
            if(!Axes)d.PushClip(new RectangleGeometry(new Rect(0,0,w,h)));
            double scale=Math.Max(1,rate);
            Point? last=null;
            foreach(var p in points){if(!double.IsFinite(p.Rate)){last=null;continue;}var next=new Point(X(p.At),h-1-p.Rate/scale*(h-2));if(last.HasValue)d.DrawLine(new Pen(Brushes.WhiteSmoke,1.5),last.Value,next);else d.DrawEllipse(Brushes.WhiteSmoke,null,next,1.5,1.5);last=next;}
            if(!Axes)d.Pop();
        }
        if(Axes){d.Pop();d.Pop();}
    }
}

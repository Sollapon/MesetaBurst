using System.Globalization;
using System.Windows;
using System.Windows.Media;
using Meseta.Measurement;
namespace MesetaOverlayProbe;

internal sealed class StatisticsPlot:FrameworkElement
{
    Checkpoint[] sessions=[];
    const double Left=69,Right=56;
    public StatisticsPlot()
    {
        Height=230;
        MouseMove+=(_,e)=>Describe(e.GetPosition(this).X);
        MouseLeave+=(_,_)=>HoverTips.Clear(this);
    }
    internal void Describe(double x)
    {
        if(sessions.Length==0||x<Left||x>ActualWidth-Right){
            if(ToolTip!=null)HoverTips.Clear(this);
            return;
        }
        int i=Math.Clamp((int)((x-Left)*sessions.Length/Math.Max(1,ActualWidth-Left-Right)),0,sessions.Length-1);
        var s=sessions[i];
        var c=s.Conditions;
        static string Boost(int index,decimal? value)=>value.HasValue?FilterLabel.For(index,value.Value.ToString()).Text:"未入力";
        string rate=s.Hourly is long n?$"{n:N0}/h":"—";
        ToolTip=$"{Metrics.Date(s.Start)}　{(c.Field==""?"未入力":c.Field)} R{c.Rank?.ToString()??"—"}\n"
            +$"総合時給　{rate}\n獲得N-メセタ　{Boost(3,c.Meseta)}\nレアドロップ倍率　{Boost(4,c.Rare)}";
    }
    public void SetSessions(Checkpoint[] data)
    {
        HoverTips.Clear(this);
        sessions=data;
        MinWidth=Math.Max(240,data.Length*18d+Left+Right);
        InvalidateVisual();
    }
    protected override void OnRender(DrawingContext d)
    {
        double w=ActualWidth-Left-Right,h=ActualHeight-40;
        if(w<=0||h<=0)return;
        d.DrawRectangle(new SolidColorBrush(Color.FromRgb(27,34,43)),null,new Rect(0,0,ActualWidth,ActualHeight));
        void Label(string text,double x,double y,bool right=false){
            var run=new FormattedText(text,CultureInfo.CurrentCulture,FlowDirection.LeftToRight,new Typeface("Yu Gothic UI"),
                11,Brushes.LightSteelBlue,VisualTreeHelper.GetDpi(this).PixelsPerDip);
            d.DrawText(run,new(Math.Clamp(right?x-run.Width:x,0,Math.Max(0,ActualWidth-run.Width-2)),y));
        }
        if(sessions.Length==0){Label("対象なし",ActualWidth/2-22,ActualHeight/2-8);return;}
        const double top=14;
        double baseline=top+h;
        for(int tick=0;tick<4;tick++){
            double y=baseline-tick*h/3;
            d.DrawLine(new Pen(tick==0?Brushes.SlateGray:MeterLine,1),new(Left,y),new(Left+w,y));
        }
        var rates=Array.ConvertAll(sessions,s=>HourlyRate.Raw(s.Total.Farming,s.Elapsed));
        var maxRate=rates.Max();
        var peakBoost=sessions.Max(s=>HourlyRate.Stack(s.Conditions.Meseta,s.Conditions.Rare));
        double rate=Math.Max(1,(double)(maxRate??0)),boost=Math.Max(1,peakBoost??0);
        var maxLabel=sessions[Array.IndexOf(rates,maxRate)].Hourly;
        Label(maxLabel?.ToString(maxLabel>=1_000_000_000?"0.#E+0":"N0")??"—",Left-6,top-8,true);
        Label(peakBoost.HasValue?peakBoost.Value.ToString(boost>=100000?"0.#E+0":"0.##")+"%":"—",Left+w+4,top-8);
        double slot=w/sessions.Length;
        var line=new List<Point?>();
        for(int i=0;i<sessions.Length;i++){
            var s=sessions[i];
            double x=Left+(i+.5)*slot,baseY=baseline,bw=Math.Min(20,slot*.7);
            foreach(var (n,color) in new[]{(s.Conditions.Meseta,Brushes.Goldenrod),(s.Conditions.Rare,Brushes.PaleVioletRed)}){
                if(n==null||n<=0)continue;
                double height=h*((double)n/boost);
                baseY-=height;
                d.DrawRectangle(color,null,new Rect(x-bw/2,baseY,bw,height));
            }
            line.Add(rates[i] is decimal value?new Point(x,baseline-h*((double)value/rate)):null);
        }
        Point? last=null;
        var stroke=new Pen(Brushes.WhiteSmoke,1.6);
        foreach(var point in line){
            if(point.HasValue){
                if(last.HasValue)d.DrawLine(stroke,last.Value,point.Value);
                d.DrawEllipse(Brushes.WhiteSmoke,null,point.Value,2.6,2.6);
            }
            last=point;
        }
        if(sessions.Length>1)Label("1",Left,baseline+3);
        Label(sessions.Length+" 件",Left+w,baseline+3,true);
    }
    static readonly Brush MeterLine=new SolidColorBrush(Color.FromRgb(51,61,72));
}

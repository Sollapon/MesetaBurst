using System.Globalization;
using System.Windows.Media;
using System.Windows;
namespace MesetaOverlayProbe;
internal sealed partial class TrendChart
{
    internal long OffsetNs{get;set;}
    internal const double AxisLeft=48,AxisRight=58;
    internal double PlotWidth=>Math.Max(1,ActualWidth-AxisLeft-AxisRight);
    internal bool InPlot(Point p)=>p.X>=AxisLeft && p.X<=ActualWidth-AxisRight && p.Y>=10 && p.Y<=ActualHeight-20;
    internal bool Axes{get;init;}
    internal string AxisEnd{get;init;}="現在";
    static readonly Brush Plot=new SolidColorBrush(Color.FromRgb(27,34,43));
    void DrawAxes(DrawingContext d,double left,double top,double width,double height,double maximum,double rate,double offset,double minutes){
        void Label(string text,double x,double y,int align){
            var run=new FormattedText(text,CultureInfo.CurrentCulture,FlowDirection.LeftToRight,new Typeface("Yu Gothic UI"),10,Brushes.LightSteelBlue,VisualTreeHelper.GetDpi(this).PixelsPerDip);
            d.DrawText(run,new Point(x-(align==0?run.Width/2:align<0?run.Width:0),y));
        }
        static string Number(double n)=>!double.IsFinite(n)?"—":n>=1e9?n.ToString("0.#E+0"):
            n>=10000?$"{Math.Round(n/10000,1,MidpointRounding.ToEven):0.#}万":Math.Round(n,MidpointRounding.ToEven).ToString("0");
        var pen=new Pen(new SolidColorBrush(Color.FromRgb(57,69,80)),1);
        for(int i=0;i<=3;i++){
            double ratio=i/3d,y=top+height*(1-ratio);d.DrawLine(pen,new Point(left,y),new Point(left+width,y));
            if(i>0){Label(Number(maximum*ratio),left-3,y-7,-1);Label(Number(rate*ratio)+"/h",left+width+3,y-7,1);}
        }
        for(int i=0;i<=4;i++){
            var text=FullPeriod?$"{offset+minutes*i/4:0.#}分":i==4?AxisEnd:$"-{60-i*15}分";
            Label(text,left+width*i/4,top+height+1,0);
        }
    }
}

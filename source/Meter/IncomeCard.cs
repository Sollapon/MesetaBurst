using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Meseta.Measurement;
namespace MesetaOverlayProbe;
internal sealed class IncomeCard:Grid
{
    readonly TextBlock burst=new(),normal=new(),burstRate=new(),normalRate=new(),auto=new(),share=new(),extra=new(),excluded=new();
    readonly SharePie pie=new(){Width=26,Height=26,Margin=new Thickness(5,0,0,0)};
    public IncomeCard(){
        foreach(int weight in new[]{46,30,24})ColumnDefinitions.Add(new(){Width=new GridLength(weight,GridUnitType.Star)});
        Grid Section(int index,int columns){
            var g=new Grid{VerticalAlignment=VerticalAlignment.Center};
            for(int i=0;i<columns;i++)g.ColumnDefinitions.Add(new(){Width=i==0?GridLength.Auto:new GridLength(1,GridUnitType.Star)});
            var border=new Border{Child=g,Background=new SolidColorBrush(Color.FromRgb(32,38,46)),Margin=new Thickness(2),Padding=new Thickness(12,6,12,6)};
            Grid.SetColumn(border,index);Children.Add(border);return g;
        }
        void AddRow(Grid grid,string label,TextBlock amount,TextBlock? hourly=null){
            int row=grid.RowDefinitions.Count;grid.RowDefinitions.Add(new(){Height=GridLength.Auto});
            var title=new TextBlock{Text=label,FontSize=12,Foreground=ProductUi.LabelBrush};
            void Cell(UIElement item,int col){Grid.SetRow(item,row);Grid.SetColumn(item,col);grid.Children.Add(item);}
            Cell(title,0);Cell(new Viewbox{Child=amount,HorizontalAlignment=HorizontalAlignment.Right,StretchDirection=StretchDirection.DownOnly},1);
            if(hourly!=null){hourly.FontSize=12;Cell(new Viewbox{Child=hourly,HorizontalAlignment=HorizontalAlignment.Right,StretchDirection=StretchDirection.DownOnly},2);}
        }
        var left=Section(0,3);AddRow(left,"バースト",burst,burstRate);AddRow(left,"非バースト",normal,normalRate);
        var middle=Section(1,1);middle.ColumnDefinitions[0].Width=new GridLength(1,GridUnitType.Star);var stack=new StackPanel();middle.Children.Add(stack);
        stack.Children.Add(new TextBlock{Text="自動売却",FontSize=12,Foreground=ProductUi.LabelBrush,ToolTip="少額の未分類収入を含むため、収入源には推定が含まれます。"});
        var values=new StackPanel{Orientation=Orientation.Horizontal};values.Children.Add(auto);share.VerticalAlignment=VerticalAlignment.Center;share.Margin=new Thickness(5,0,0,0);values.Children.Add(share);values.Children.Add(pie);
        stack.Children.Add(new Viewbox{Child=values,Margin=new Thickness(12,0,0,0),HorizontalAlignment=HorizontalAlignment.Left,StretchDirection=StretchDirection.DownOnly});
        var right=Section(2,2);AddRow(right,"その他収入",extra);AddRow(right,"除外収入",excluded);
        foreach(var n in new[]{burst,normal,auto,extra,excluded}){n.FontSize=16;n.FontWeight=FontWeights.SemiBold;}Update(null);
    }
    public void Update(Checkpoint? s){
        static void Set(TextBlock t,long? value){t.Text=value?.ToString("N0")??"—";t.Opacity=value==0?.55:1;}
        Set(burst,s?.Burst.Farming);Set(normal,s?.Normal.Farming);Set(extra,s?.SessionExtra);Set(excluded,s==null?null:IncomeCorrections.Excluded(s));
        burstRate.Text=Metrics.Rate(s?.Burst.Farming??0,s?.BurstNs??0)+"/h";normalRate.Text=Metrics.Rate(s?.Normal.Farming??0,s?.NormalNs??0)+"/h";
        long? a=s==null?null:SessionStatistics.IncludedAuto(s);long total=s?.Total.Farming??0;Set(auto,a);
        share.Text="（"+(a.HasValue?Metrics.Ratio(a.Value,total):"—")+"）";pie.Set(a.HasValue&&total>0?(double)a.Value/total:null);
    }
    sealed class SharePie:FrameworkElement{
        double? ratio;
        public void Set(double? value){if(ratio==value)return;ratio=value;InvalidateVisual();}
        protected override void OnRender(DrawingContext d){
            double r=Math.Max(0,Math.Min(ActualWidth,ActualHeight)/2-1);var c=new Point(ActualWidth/2,ActualHeight/2);
            d.DrawEllipse(ratio.HasValue?Brushes.SlateGray:null,new Pen(Brushes.LightSlateGray,1),c,r,r);
            if(ratio is not >0)return;
            if(ratio>=1){d.DrawEllipse(Brushes.LightSteelBlue,null,c,r,r);return;}
            double a=ratio.Value*Math.PI*2;
            var wedge=new StreamGeometry();using(var g=wedge.Open()){g.BeginFigure(c,true,true);g.LineTo(new(c.X,c.Y-r),true,false);g.ArcTo(new(c.X+r*Math.Sin(a),c.Y-r*Math.Cos(a)),new(r,r),0,ratio>.5,SweepDirection.Clockwise,true,false);}
            d.DrawGeometry(Brushes.LightSteelBlue,null,wedge);
        }
    }
}

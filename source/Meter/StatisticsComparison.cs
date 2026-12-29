using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Meseta.Measurement;
using static Meseta.Measurement.ComparisonMetric;

namespace MesetaOverlayProbe;
internal sealed partial class MeterWindow
{
    readonly ComboBox comparisonMode=new(),comparisonMetric=new(),comparisonKind=new();
    readonly StackPanel comparisonRows=new();
    readonly ScrollViewer comparisonScroll=new(){HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled,
        VerticalScrollBarVisibility=ScrollBarVisibility.Auto,MaxHeight=620};
    readonly TextBlock comparisonCaption=Text(12);
    FrameworkElement kindSelector=null!;
    Expander? selectedGroup;
    static string MetricName(ComparisonMetric metric)=>metric switch{
        OverallHourly=>"総合時給",BurstHourly=>"バースト時給",Duty=>"バースト稼働率",AutoHourly=>"自動売却時給",
        FRate=>"F発生率",MeanIncome=>"平均収入",MeanAuto=>"平均自動売却額",MeanKills=>"平均討伐数",
        KillsPerMinute=>"討伐数/分",IncomePerKill=>"収入/体",_=>throw new ArgumentOutOfRangeException(nameof(metric))
    };

    void BuildComparison(Panel page)
    {
        var card=Card(page,"条件別の比較");
        comparisonCaption.Foreground=ProductUi.LabelBrush;
        HeaderAction(card,comparisonCaption);
        var filters=new Grid{Margin=new Thickness(0,0,0,8)};
        card.Children.Add(filters);
        FrameworkElement Selector(string title,ComboBox box,string[] options,double weight){
            var col=new StackPanel{Margin=new Thickness(4,2,4,2)};
            col.Children.Add(StatText(title,12,ProductUi.LabelBrush));
            box.Margin=new Thickness(0,3,0,0);
            box.ItemsSource=options;
            box.SelectedIndex=0;
            System.Windows.Automation.AutomationProperties.SetName(box,title);
            box.SelectionChanged+=(_,_)=>PaintComparison();
            col.Children.Add(box);
            Grid.SetColumn(col,filters.ColumnDefinitions.Count);
            filters.ColumnDefinitions.Add(new(){Width=new GridLength(weight,GridUnitType.Star)});
            filters.Children.Add(col);
            return col;
        }
        Selector("比較方法",comparisonMode,["エリア・ランク別","ブースト別"],1.5);
        Selector("指標",comparisonMetric,Enum.GetValues<ComparisonMetric>().Select(MetricName).ToArray(),1.8);
        kindSelector=Selector("属性",comparisonKind,["通常","F"],.82);
        kindSelector.Visibility=Visibility.Collapsed;
        comparisonScroll.Content=comparisonRows;
        card.Children.Add(comparisonScroll);
    }

    static FrameworkElement ComparisonLabel(ComparisonKey key,ComparisonMode mode)
    {
        if(mode==ComparisonMode.AreaRank){
            var field=StatText(key.Area??"未入力",13.5);
            field.Name="AreaName";
            field.TextTrimming=TextTrimming.CharacterEllipsis;
            var rank=StatText(" R"+(key.Rank?.ToString()??"—"),13.5,Brushes.LightSteelBlue);
            var line=new Grid{HorizontalAlignment=HorizontalAlignment.Left,ToolTip=field.Text+rank.Text};
            line.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
            line.ColumnDefinitions.Add(new(){Width=GridLength.Auto});
            line.Children.Add(field);
            Grid.SetColumn(rank,1);
            line.Children.Add(rank);
            return line;
        }
        var pair=new StackPanel{Orientation=Orientation.Horizontal};
        var tips=new List<string>();
        foreach(var (index,value) in new[]{(3,key.Meseta),(4,key.Rare)}){
            var label=FilterLabel.For(index,value?.ToString()??"未入力");
            pair.Children.Add(ProductUi.Icon(index==3?"meseta_boost":"rare_boost",16));
            var text=StatText(label.Text,13.5);
            text.Margin=new Thickness(3,0,index==3?10:0,0);
            pair.Children.Add(text);
            tips.Add(label.Tip);
        }
        pair.ToolTip=string.Join(Environment.NewLine,tips);
        return StatFit(pair,HorizontalAlignment.Left);
    }
    static FrameworkElement ComparisonHeader(ComparisonRow row,ComparisonMode mode,ComparisonMetric metric,bool f,decimal max)
    {
        var grid=new Grid{Height=47};
        foreach(double w in new[]{1.6,1.35,1.08})grid.ColumnDefinitions.Add(new(){Width=new GridLength(w,GridUnitType.Star)});
        grid.Children.Add(ComparisonLabel(row.Key,mode));
        var totals=row.Totals;
        var reading=totals.Read(metric,f);
        var a=f?totals.Complete.F:totals.Complete.Normal;
        var marker=new ComparisonMark(reading.Value,max,metric==MeanKills?a.Minimum:null,metric==MeanKills?a.Maximum:null,
            SessionStatistics.ByAttribute(metric)&&f?BurstStyle.FColor:Brushes.CornflowerBlue,metric==MeanKills){Margin=new Thickness(10,0,10,0)};
        if(metric==MeanKills&&reading.Value.HasValue)
            marker.ToolTip=$"最小 {a.Minimum:N0}体　平均 {a.MeanKills:N0}体　最大 {a.Maximum:N0}体";
        Grid.SetColumn(marker,1);
        grid.Children.Add(marker);
        string count=metric switch{
            FRate=>$"F {reading.Subset:N0}/{reading.Count:N0}回",
            MeanKills or KillsPerMinute or IncomePerKill=>$"判明 {reading.Subset:N0}/{reading.Count:N0}回",
            MeanIncome or MeanAuto=>$"{reading.Count:N0}回",
            _=>$"{reading.Count:N0}件"
        };
        var values=new StackPanel{VerticalAlignment=VerticalAlignment.Center};
        var value=totals.Display(metric,f);
        if(metric is OverallHourly or BurstHourly or AutoHourly)value=PerHour(value);
        values.Children.Add(StatFit(StatText(value,16,strong:true)));
        values.Children.Add(StatFit(StatText(count,12,ProductUi.LabelBrush)));
        values.ToolTip=MetricName(metric)+"　"+value+Environment.NewLine+count;
        Grid.SetColumn(values,2);
        grid.Children.Add(values);
        return grid;
    }
    static FrameworkElement ComparisonDetails(StatisticsTotals totals)
    {
        var panel=new StackPanel();
        void Section(string title,string count){
            var band=new DockPanel{Margin=new Thickness(5,6,5,3)};
            var number=StatText(count,13,ProductUi.LabelBrush);
            DockPanel.SetDock(number,Dock.Right);
            band.Children.Add(number);
            band.Children.Add(StatText(title,14,Brushes.LightSteelBlue,true));
            panel.Children.Add(band);
        }
        Section("セッション全体",$"対象 {totals.Count:N0}件");
        var all=new UniformGrid{Columns=3};
        panel.Children.Add(all);
        DetailCell(all,"総合時給",PerHour(totals.Display(OverallHourly)));
        DetailCell(all,"バースト時給",PerHour(totals.Display(BurstHourly)));
        DetailCell(all,"自動売却時給",PerHour(totals.Display(AutoHourly)));
        DetailCell(all,"総計測時間",Metrics.Duration(totals.Elapsed));
        DetailCell(all,"バースト稼働率",totals.Display(Duty));
        DetailCell(all,"F発生率",totals.Display(FRate));
        panel.Children.Add(new Border{Height=1,Background=Brush("#384655"),Margin=new Thickness(5,6,5,0)});
        Section("完全バースト",$"合計 {totals.Complete.Count:N0}回");
        CompleteRows(panel,totals.Complete,expanded:true);
        return Backdrop(panel);
    }
    void ComparisonLegend(int count,ComparisonMetric metric,bool f)
    {
        comparisonCaption.Inlines.Clear();
        if(count==0||metric!=MeanKills){
            comparisonCaption.Text=count==0?"対象なし":$"{count:N0} グループ　行を選択して詳細を表示";
            return;
        }
        var line=new System.Windows.Shapes.Path{Stroke=f?BurstStyle.FColor:Brushes.CornflowerBlue,
            StrokeThickness=1.5,Data=Geometry.Parse("M1,0 V10 M1,5 H22 M22,0 V10")};
        comparisonCaption.Inlines.Add(new System.Windows.Documents.InlineUIContainer(line){BaselineAlignment=BaselineAlignment.Center});
        comparisonCaption.Inlines.Add(" 最小～最大　　");
        comparisonCaption.Inlines.Add(new System.Windows.Documents.Run("●"){Foreground=Brushes.White});
        comparisonCaption.Inlines.Add(" 平均");
    }
    void PaintComparison()
    {
        if(selectedStatistics==null||comparisonMetric.SelectedIndex<0||comparisonMode.SelectedIndex<0)return;
        var mode=(ComparisonMode)comparisonMode.SelectedIndex;
        var metric=(ComparisonMetric)comparisonMetric.SelectedIndex;
        bool f=SessionStatistics.ByAttribute(metric)&&comparisonKind.SelectedIndex==1;
        kindSelector.Visibility=SessionStatistics.ByAttribute(metric)?Visibility.Visible:Visibility.Collapsed;
        var rows=selectedStatistics.Compare(mode,metric,f);
        comparisonRows.Children.Clear();
        selectedGroup=null;
        ComparisonLegend(rows.Length,metric,f);
        if(rows.Length==0){
            comparisonRows.Children.Add(StatText("条件に合うセッションがありません。",13,ProductUi.LabelBrush));
            return;
        }
        decimal max=metric switch{
            Duty or FRate=>1m,
            MeanKills=>StatisticsRows.KillMaximum(selectedStatistics.Totals.Complete),
            _=>rows.Max(row=>row.Totals.Read(metric,f).Value??0)
        };
        foreach(var row in rows){
            var expander=new Expander{Header=ComparisonHeader(row,mode,metric,f,max),Margin=new Thickness(0,0,0,2)};
            expander.SetResourceReference(StyleProperty,"StatisticsExpander");
            expander.Expanded+=(_,_)=>{
                if(selectedGroup!=null&&selectedGroup!=expander)selectedGroup.IsExpanded=false;
                selectedGroup=expander;
                expander.Content??=ComparisonDetails(row.Totals);
            };
            comparisonRows.Children.Add(expander);
        }
    }
}

internal sealed class ComparisonMark(decimal? value,decimal maximum,long? low,long? high,Brush color,bool range):FrameworkElement
{
    protected override void OnRender(DrawingContext d)
    {
        if(ActualWidth<10||(!range&&!value.HasValue))return;
        double y=ActualHeight/2;
        double Position(decimal v)=>4+(ActualWidth-8)*(maximum<=0?0:(double)Math.Clamp(v/maximum,0m,1m));
        d.DrawRectangle(Brushes.Transparent,null,new Rect(0,0,ActualWidth,ActualHeight));
        d.DrawLine(new Pen(Brushes.DarkSlateGray,1),new(4,y),new(ActualWidth-4,y));
        if(!value.HasValue)return;
        if(range){
            if(low.HasValue&&high.HasValue&&low.Value<high.Value){
                double left=Position(low.Value),right=Position(high.Value);
                var cap=new Pen(color,1.5);
                d.DrawLine(new Pen(color,2),new(left,y),new(right,y));
                d.DrawLine(cap,new(left,y-5),new(left,y+5));
                d.DrawLine(cap,new(right,y-5),new(right,y+5));
            }
            d.DrawEllipse(Brushes.White,null,new(Position(value.Value),y),3.5,3.5);
        }else{
            d.DrawRoundedRectangle(color,null,new Rect(4,y-5,Position(value.Value)-4,10),2,2);
        }
    }
}

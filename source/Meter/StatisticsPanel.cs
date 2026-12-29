using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Meseta.Measurement;
using static Meseta.Measurement.ComparisonMetric;

namespace MesetaOverlayProbe;
internal sealed partial class MeterWindow
{
    readonly StatisticsPlot progression=new();
    readonly StackPanel completeTable=new(),statsBreakdown=new();
    readonly Expander statsDetail=new(){Header="詳細　収入内訳・基準時間別の内訳",FontSize=14};
    readonly TextBlock fShare=Text(14);
    StatisticsSelection? selectedStatistics;

    void BuildStats(Panel p)
    {
        Resources.MergedDictionaries.Add(new ResourceDictionary{
            Source=new Uri("/MesetaBurst;component/Statistics.xaml",UriKind.Relative)});
        BuildFilters();
        var totals=Card(p,"セッション全体");
        Tiles(totals,["総合時給","総計測時間","バースト稼働率"],statMetrics,3);

        var trend=Card(p,"セッション別時給推移");
        trend.Children.Add(new ScrollViewer{Content=progression,HorizontalScrollBarVisibility=ScrollBarVisibility.Auto,
            VerticalScrollBarVisibility=ScrollBarVisibility.Disabled});
        var legend=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(0,4,0,0)};
        trend.Children.Add(legend);
        void Legend(string name,Brush marker)
        {
            var label=new TextBlock{Foreground=ProductUi.LabelBrush,Margin=new Thickness(8,2,8,2)};
            label.Inlines.Add(new System.Windows.Documents.Run(name[..1]){Foreground=marker});
            label.Inlines.Add(new System.Windows.Documents.Run(name[1..]));
            legend.Children.Add(label);
        }
        Legend("━ 総合時給",Brushes.WhiteSmoke);
        Legend("■ 獲得N-メセタ",Brushes.Goldenrod);
        Legend("■ レアドロップ倍率",Brushes.PaleVioletRed);
        legend.ToolTip="棒の高さは入力した2つの倍率の合計です。実際の獲得倍率を示すものではありません。";

        var complete=Card(p,"完全バースト");
        HeaderAction(complete,fShare);
        complete.Children.Add(completeTable);
        statsDetail.SetResourceReference(StyleProperty,"StatisticsExpander");
        statsDetail.Content=statsBreakdown;
        p.Children.Add(new Border{Background=Brush("#272D35"),CornerRadius=new CornerRadius(6),
            Padding=new Thickness(8,4,8,4),Child=statsDetail});
        void Resize(object sender,RoutedEventArgs args){
            progression.Height=statsDetail.IsExpanded?(filterPanel.IsExpanded?150:184):230;
        }
        filterPanel.Expanded+=Resize;
        filterPanel.Collapsed+=Resize;
        statsDetail.Expanded+=Resize;
        statsDetail.Collapsed+=Resize;
    }

    static string NumberText(decimal? value,string format="N0")=>value?.ToString(format)??"—";
    static string PerHour(string value)=>value=="—"?value:value+"/h";
    static string AutoText(decimal? auto,decimal? share)=>NumberText(auto)+" （"+NumberText(share,"P1")+"）";
    static TextBlock StatText(string label,double size=13,Brush? color=null,bool strong=false)=>
        new(){Text=label,FontSize=size,Foreground=color??Brushes.WhiteSmoke,
            FontWeight=strong?FontWeights.SemiBold:FontWeights.Normal,
            TextWrapping=TextWrapping.NoWrap,VerticalAlignment=VerticalAlignment.Center};
    static Viewbox StatFit(UIElement item,HorizontalAlignment align=HorizontalAlignment.Right)=>
        new(){Child=item,StretchDirection=StretchDirection.DownOnly,HorizontalAlignment=align,VerticalAlignment=VerticalAlignment.Center};
    static void StatRow(Panel host,double[] widths,string[] cells,bool heading=false,bool summary=false,bool attributes=false,bool topLine=false)
    {
        var row=new Grid{Height=heading?23:summary?31:24};
        for(int i=0;i<cells.Length;i++){
            row.ColumnDefinitions.Add(new(){Width=new GridLength(widths[i],GridUnitType.Star)});
            bool main=summary&&i>0;
            Brush? ink=heading?ProductUi.LabelBrush:null;
            if(attributes&&heading&&i>0)ink=i==1?Brushes.CornflowerBlue:BurstStyle.FColor;
            var text=StatText(cells[i],heading?11.5:main?15:13,ink,main||attributes&&heading);
            var box=StatFit(text,i==0?HorizontalAlignment.Left:HorizontalAlignment.Right);
            box.Margin=new Thickness(3,0,3,0);
            box.ToolTip=cells[i];
            Grid.SetColumn(box,i);
            row.Children.Add(box);
        }
        // Draw within the existing row so that the scroll extent and text positions stay unchanged.
        if(topLine||heading&&attributes){
            var line=new Border{Height=1,Background=Brush(heading?"#506070":"#3C4753"),
                VerticalAlignment=heading?VerticalAlignment.Bottom:VerticalAlignment.Top,
                IsHitTestVisible=false,SnapsToDevicePixels=true};
            Grid.SetColumnSpan(line,cells.Length);
            row.Children.Add(line);
        }
        host.Children.Add(row);
    }
    static void CompleteRows(Panel host,BurstSummary complete,bool expanded=false)
    {
        var table=new StackPanel{Margin=new Thickness(12,2,12,4),MaxWidth=446};
        host.Children.Add(table);
        double[] widths=[1.22,1,1];
        StatRow(table,widths,["項目","通常","F"],heading:true,attributes:true);
        int index=0;
        foreach(var cells in StatisticsRows.Complete(complete,expanded))
            StatRow(table,widths,cells,summary:index++<5,
                topLine:cells[0]=="平均討伐数" || expanded&&cells[0]=="1分あたりの討伐数");
    }
    static void DetailCell(Panel panel,string title,string value)
    {
        var column=new StackPanel{Margin=new Thickness(5,3,5,3)};
        column.Children.Add(StatText(title,12,ProductUi.LabelBrush));
        var box=StatFit(StatText(value,14,strong:true),HorizontalAlignment.Left);
        box.Margin=new Thickness(12,1,0,0);
        box.ToolTip=value;
        column.Children.Add(box);
        panel.Children.Add(column);
    }
    void PaintStatistics(StatisticsSelection selection)
    {
        var totals=selection.Totals;
        statMetrics[0].Text=PerHour(totals.Display(OverallHourly));
        statMetrics[1].Text=Metrics.Duration(totals.Elapsed);
        statMetrics[2].Text=totals.Display(Duty);
        progression.SetSessions(selection.Sessions);
        fShare.Text=$"全{totals.Complete.Count:N0}回　F発生率 {totals.Display(FRate)}";
        completeTable.Children.Clear();
        CompleteRows(completeTable,totals.Complete);
        statsBreakdown.Children.Clear();
        var income=new UniformGrid{Columns=3};
        statsBreakdown.Children.Add(income);
        DetailCell(income,"総収入",NumberText(totals.Income));
        DetailCell(income,"バースト収入・時給",NumberText(totals.BurstIncome)+"　"+PerHour(totals.Display(BurstHourly)));
        DetailCell(income,"非バースト収入・時給",NumberText(totals.NormalIncome)+"　"+PerHour(Metrics.Rate(totals.NormalIncome,totals.NormalNs)));
        DetailCell(income,"うち自動売却・総収入比",AutoText(totals.Auto,totals.Income>0?totals.Auto/totals.Income:null));
        DetailCell(income,"その他収入",NumberText(totals.Extra));
        DetailCell(income,"除外収入",NumberText(totals.Excluded));
        var nominal=new StackPanel{Margin=new Thickness(0,6,0,0)};
        statsBreakdown.Children.Add(Backdrop(nominal));
        double[] widths=[1,.9,1.1,.9,1.1,1.18];
        StatRow(nominal,widths,["基準時間","通常回数","通常平均収入","F回数","F平均収入","F発生率"],true);
        foreach(int seconds in new[]{90,100,110}){
            var row=selection.ByNominal.GetValueOrDefault(seconds);
            StatRow(nominal,widths,[Metrics.Class(seconds),(row?.Normal.Count??0)+"回",NumberText(row?.Normal.MeanIncome),
                (row?.F.Count??0)+"回",NumberText(row?.F.MeanIncome),NumberText(row?.FRate,"P1")]);
        }
    }
}

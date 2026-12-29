using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Meseta.Measurement;

namespace MesetaOverlayProbe;
internal sealed partial class MeterWindow
{
    readonly ContentControl[] filterHosts=[new(),new()];
    readonly Border sharedFilters=new(){Margin=new Thickness(14,12,14,0),Padding=new Thickness(8,5,8,5),
        Background=Brush("#272D35"),CornerRadius=new CornerRadius(6)};
    readonly Expander filterPanel=new(){Header="絞り込み",FontSize=13};
    readonly TextBlock targetCount=Text(13);
    readonly StackPanel chipsLine=new(){Orientation=Orientation.Horizontal,Height=30};
    readonly record struct FilterPlaceholder(string Name)
    {
        public override string ToString()=>Name;
    }
    static readonly FilterPlaceholder anyFilter=new("全て"),missingFilter=new("未入力");
    static FilterLabel ChoiceLabel(int index,object? raw)
    {
        var label=FilterLabel.For(index,raw?.ToString()??"");
        // Only qualify the displayed label. Actual choices retain the user's exact text.
        if(index is 1 or 5 && raw is string name && (name==anyFilter.Name||name==missingFilter.Name))
            return label with {Text=label.Text+"（登録）",Tip=label.Tip+"（登録）"};
        return label;
    }
    ComboBox[] Filters()=>[period,filterField,filterRank,filterMeseta,filterRare,filterTag];

    // The same controls are placed above each page's scroll area. Neither tab has its own criteria.
    DockPanel StatisticsViewport(string title,ScrollViewer viewport)
    {
        var host=filterHosts[title=="統計"?0:1];
        host.HorizontalContentAlignment=HorizontalAlignment.Stretch;
        var page=new DockPanel{Background=viewport.Background};
        DockPanel.SetDock(host,Dock.Top);
        page.Children.Add(host);
        page.Children.Add(viewport);
        if(title=="比較"){
            viewport.SizeChanged+=(_,_)=>comparisonScroll.MaxHeight=Math.Max(148,viewport.ActualHeight-180);
        }
        return page;
    }

    static FrameworkElement FilterContent(FilterLabel label)
    {
        var line=new DockPanel{MaxWidth=105,ToolTip=label.Tip,VerticalAlignment=VerticalAlignment.Center};
        if(label.Icon is string key){
            var icon=ProductUi.Icon(key,16);
            icon.Margin=new Thickness(0,0,3,0);
            line.Children.Add(icon);
        }
        line.Children.Add(new TextBlock{Text=label.Text,TextTrimming=TextTrimming.CharacterEllipsis,
            TextWrapping=TextWrapping.NoWrap,VerticalAlignment=VerticalAlignment.Center});
        return line;
    }
    sealed class FilterConverter(int index):System.Windows.Data.IValueConverter
    {
        public object Convert(object value,Type target,object parameter,System.Globalization.CultureInfo culture)=>
            FilterContent(ChoiceLabel(index,value));
        public object ConvertBack(object value,Type target,object parameter,System.Globalization.CultureInfo culture)=>
            System.Windows.Data.Binding.DoNothing;
    }
    void ResetStatisticsFilters()
    {
        loadingRecords=true;
        try{foreach(var box in Filters())box.SelectedIndex=0;}
        finally{loadingRecords=false;}
        ShowStats();
    }
    void BuildFilters()
    {
        var grid=new Grid();
        sharedFilters.Child=grid;
        filterPanel.SetResourceReference(StyleProperty,"StatisticsExpander");
        var fields=new UniformGrid{Columns=3};
        filterPanel.Content=fields;
        grid.Children.Add(filterPanel);
        var summary=new DockPanel{Height=34,Margin=new Thickness(103,0,0,0),VerticalAlignment=VerticalAlignment.Top};
        var reset=ActionButton("解除",ResetStatisticsFilters);
        reset.Padding=new Thickness(8,2,8,2);
        DockPanel.SetDock(reset,Dock.Right);
        summary.Children.Add(reset);
        targetCount.VerticalAlignment=VerticalAlignment.Center;
        targetCount.Margin=new Thickness(2,0,9,0);
        summary.Children.Add(targetCount);
        chipsLine.SizeChanged+=(_,_)=>PaintChips();
        summary.Children.Add(chipsLine);
        grid.Children.Add(summary);
        period.ItemsSource=new[]{"全期間","直近7日","直近30日"};
        var boxes=Filters();
        for(int i=0;i<boxes.Length;i++){
            int index=i;
            var col=new StackPanel{Margin=new Thickness(4,2,4,2)};
            col.Children.Add(new TextBlock{Text=FilterLabel.Titles[i],FontSize=12,Foreground=ProductUi.LabelBrush,
                Margin=new Thickness(1,1,0,3)});
            var box=boxes[i];
            var host=new FrameworkElementFactory(typeof(ContentPresenter));
            host.SetBinding(ContentPresenter.ContentProperty,new System.Windows.Data.Binding("."){Converter=new FilterConverter(index)});
            box.ItemTemplate=new DataTemplate{VisualTree=host};
            System.Windows.Automation.AutomationProperties.SetName(box,FilterLabel.Titles[i]);
            col.Children.Add(box);
            fields.Children.Add(col);
            box.SelectionChanged+=(_,_)=>{
                box.ToolTip=box.SelectedItem is {} raw?ChoiceLabel(index,raw).Tip:null;
                ShowStats();
            };
        }
        period.SelectedIndex=0;
    }

    void UpdateFilterChoices()
    {
        // Placeholders remain distinct even when a user's tag or area literally reads 「全て」 or 「未入力」.
        void Choices(ComboBox box,IEnumerable<string?> options)
        {
            var selected=box.SelectedItem;
            var list=options.Where(x=>!string.IsNullOrWhiteSpace(x)).Distinct().Order().Cast<object>()
                .Prepend(anyFilter).Append(missingFilter).ToArray();
            box.ItemsSource=list;
            box.SelectedItem=list.Contains(selected)?selected:anyFilter;
        }
        Choices(filterField,records.Select(s=>s.Conditions.Field));
        Choices(filterRank,records.Select(s=>s.Conditions.Rank?.ToString()));
        Choices(filterMeseta,records.Select(s=>s.Conditions.Meseta?.ToString()));
        Choices(filterRare,records.Select(s=>s.Conditions.Rare?.ToString()));
        Choices(filterTag,records.SelectMany(s=>s.Conditions.Tags.Split(' ')));
    }
    StatisticsFilter ActiveFilters()
    {
        int days=period.SelectedIndex switch{1=>7,2=>30,_=>0};
        long? from=days==0?null:DateTimeOffset.Now.AddDays(-days).ToUnixTimeMilliseconds()*1000000;
        static FilterOption<string?> StringValue(ComboBox box)=>new(box.SelectedItem as string,box.SelectedIndex>0);
        static FilterOption<decimal?> Number(ComboBox box)=>
            new(decimal.TryParse(box.SelectedItem as string,out var value)?value:null,box.SelectedIndex>0);
        var rank=new FilterOption<int?>(int.TryParse(filterRank.SelectedItem as string,out var r)?r:null,filterRank.SelectedIndex>0);
        return new(from,StringValue(filterField),rank,Number(filterMeseta),Number(filterRare),StringValue(filterTag));
    }
    void PaintChips()
    {
        var labels=Filters().Select((box,index)=>(box,index)).Where(x=>x.box.SelectedIndex>0)
            .Select(x=>ChoiceLabel(x.index,x.box.SelectedItem)).ToArray();
        chipsLine.Children.Clear();
        if(labels.Length==0){
            chipsLine.Children.Add(new TextBlock{Text="絞り込みなし",Foreground=ProductUi.LabelBrush,VerticalAlignment=VerticalAlignment.Center});
            return;
        }
        double available=chipsLine.ActualWidth;
        for(int i=0;i<labels.Length;i++){
            var label=labels[i];
            var badge=Backdrop(FilterContent(label));
            badge.ToolTip=label.Tip;
            badge.Padding=new Thickness(5,1,5,1);
            badge.Measure(new Size(double.PositiveInfinity,30));
            double width=Math.Ceiling(badge.DesiredSize.Width)+2;
            if(width+(i+1<labels.Length?44:0)>available){
                var more=ActionButton("+"+(labels.Length-i),()=>filterPanel.IsExpanded=true);
                more.Padding=new Thickness(6,0,6,0);
                more.ToolTip=string.Join(Environment.NewLine,labels.Skip(i).Select(x=>x.Tip));
                chipsLine.Children.Add(more);
                break;
            }
            available-=width;
            chipsLine.Children.Add(badge);
        }
    }
    void ShowStats()
    {
        if(loadingRecords||tabs.SelectedIndex is not (2 or 3))return;
        int index=tabs.SelectedIndex-2;
        filterHosts[1-index].Content=null;
        filterHosts[index].Content=sharedFilters;
        selectedStatistics=SessionStatistics.Select(records,ActiveFilters());
        targetCount.Text=$"対象 {selectedStatistics.Totals.Count:N0}件";
        int oldCount=records.Count(s=>!ProductVersion.Supported(s.Specification));
        targetCount.ToolTip=oldCount==0?null:$"旧形式 {oldCount:N0}件は統計の対象外です。";
        PaintChips();
        PaintStatistics(selectedStatistics);
        PaintComparison();
    }
}

using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Meseta.Measurement;
namespace MesetaOverlayProbe;

internal static class ProductUi
{
    [System.Runtime.InteropServices.DllImport("dwmapi.dll")]
    static extern int DwmSetWindowAttribute(nint hwnd,int attr,ref int value,int size);
    internal static ImageSource IconSource(string name)=>new BitmapImage(new Uri("pack://application:,,,/MesetaBurst;component/Icons/"+name+".png"));
    internal static Image Icon(string name,double size=18) => new() {Width=size,Height=size,
        Source=IconSource(name),VerticalAlignment=VerticalAlignment.Center,Stretch=Stretch.Uniform};
    internal static readonly Brush LabelBrush=new SolidColorBrush(Color.FromRgb(157,174,194));
    internal static void Theme(Window window)
    {
        window.Background=new SolidColorBrush(Color.FromRgb(30,35,41));
        window.Foreground=Brushes.WhiteSmoke;
        if(window is not MeterWindow){
            window.SourceInitialized+=(_,_)=>{
                int dark=1;
                DwmSetWindowAttribute(new System.Windows.Interop.WindowInteropHelper(window).Handle,20,ref dark,sizeof(int));
            };
        }
        window.FontFamily=new FontFamily("Yu Gothic UI");window.Foreground=new SolidColorBrush(Color.FromRgb(229,237,245));
        window.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/MesetaBurst;component/Theme.xaml",UriKind.Relative)});

    }
}
internal sealed partial class MeterWindow
{
    readonly TextBlock[] metricValues=Enumerable.Range(0,4).Select(_=>Text(21)).ToArray();
    readonly TrendChart utilization=new(true);
    readonly Dictionary<int,Button> eyes=new();
    readonly TextBlock rowCount=Text();
    // Keep the previous income share (1.35 out of 5.90) and its width-dependent inset.
    readonly DataGrid burstList=Table(("属性","Attribute",1.22),("状態","Participation",1.05),("収入","Income",1.35),("討伐数","Kills",.72),("計測(秒)","Time",.78),("基準(秒)","Nominal",.78));
    readonly DataGrid sessions=Table(("開始日時","Date",110),("エリア・ランク","Area",178),("獲得N-メセタ倍率","Boost",48),("レアドロップ倍率","Rare",48),("時間","Time",66),("総収入","Income",88),("時給","Hourly",88),("状態","State",44));
    Button liveCorrection=null!;
        readonly IncomeCard liveIncome=new(),savedIncome=new();
    Button? fewer,more;
    readonly Image[] statusIcons=Enumerable.Range(0,4).Select(_=>ProductUi.Icon("idle",21)).ToArray();
    readonly TextBlock savedCount=Text();
    readonly TextBlock[] historyMetrics=Enumerable.Range(0,4).Select(_=>Text(18)).ToArray();
    readonly TextBlock[] statMetrics=Enumerable.Range(0,3).Select(_=>Text(23)).ToArray();

    readonly Dictionary<TextBlock,Viewbox> metricBoxes=new();
    void Tiles(Panel parent,IReadOnlyList<string> names,TextBlock[] values,int cols){
        var grid=new UniformGrid{Columns=cols};parent.Children.Add(grid);
        for(int i=0;i<names.Count;i++){
            var panel=new StackPanel{Margin=new Thickness(6,4,6,4)};var heading=new StackPanel{Orientation=Orientation.Horizontal};panel.Children.Add(heading);heading.Children.Add(new TextBlock{Text=names[i],FontSize=12,Foreground=ProductUi.LabelBrush,Margin=new Thickness(0)});values[i].Margin=new Thickness(0,4,0,4);values[i].FontWeight=FontWeights.SemiBold;values[i].TextWrapping=TextWrapping.NoWrap;panel.Children.Add(metricBoxes[values[i]]=new Viewbox{Child=values[i],Margin=new Thickness(12,1,0,0),HorizontalAlignment=HorizontalAlignment.Left,StretchDirection=StretchDirection.DownOnly});
            grid.Children.Add(new Border{Child=i<3?MetricDock(panel,new[]{"hour","clock","duty"}[i]):panel,Padding=new Thickness(i<3?6:0,0,0,0),Background=Brush("#20262E"),CornerRadius=new CornerRadius(4),Margin=new Thickness(2)});
        }
    }
    Button Eye(int index,string title){
        var button=ActionButton("",()=>{
            if(!prefs.Toggle(index))return;
            RefreshEyes();Save();
        });
        button.SetResourceReference(StyleProperty,"EyeButton");button.Padding=new Thickness(6,3,6,3);
        button.HorizontalAlignment=HorizontalAlignment.Right;button.VerticalAlignment=VerticalAlignment.Center;
        button.Tag=title+"のオーバーレイ表示";eyes[index]=button;return button;
    }
    void RefreshEyes(){
        foreach(var pair in eyes){
            bool on=prefs.Shown(pair.Key);
            bool last=!prefs.CanToggle(pair.Key);
            pair.Value.IsEnabled=!last;ToolTipService.SetShowOnDisabled(pair.Value,true);
            pair.Value.ToolTip=last?"最低1項目の表示が必要です":pair.Value.Tag;
            pair.Value.Content=ProductUi.Icon(on?"eye":"eye-off",16);
            System.Windows.Automation.AutomationProperties.SetName(pair.Value,pair.Value.ToolTip+" "+(on?"ON":"OFF"));
        }
        if(fewer!=null)fewer.IsEnabled=prefs.HistoryVisible&&prefs.Rows>1;if(more!=null)more.IsEnabled=prefs.HistoryVisible&&prefs.Rows<10;
        rowCount.Text=prefs.Rows.ToString();
    }
    readonly TextBlock sessionStatus=Text(),historyCount=Text(),burstCount=Text();
    readonly TextBlock[] statusCells=Enumerable.Range(0,4).Select(_=>Text(13)).ToArray();
    void PaintStatus(MeterView? v,bool suppressPse=false){
        string[] labels=["NGS","PSEゲージ","ActionLog","保存状態"];
        string[] values=[v?.GameConnected==true?"接続済み":"未接続",v?.Active!=true||suppressPse?"待機":v.ScreenWarning?"認識不能":"認識中",v?.Log??"待機",SaveLabel(v)];
        for(int i=0;i<labels.Length;i++){
            string symbol=i switch{0=>v?.GameConnected==true?"ok":"idle",1=>v?.Active!=true||suppressPse?"idle":v.ScreenWarning?"help":"ok",2=>v?.LogWarning==true?"alert":v?.Log=="監視中"?"ok":"idle",_=>values[i]=="保存失敗"?"alert":values[i] is "途中保存済" or "保存済み"?"ok":"idle"};
            if(statusIcons[i].Tag as string!=symbol){statusIcons[i].Source=ProductUi.Icon(symbol).Source;statusIcons[i].Tag=symbol;}
            statusCells[i].Text=i==3?values[i]:labels[i];statusCells[i].ToolTip=statusIcons[i].ToolTip=i==0?v?.Connection:values[i];
        }
    }
    static Border Backdrop(UIElement child)=>new(){Child=child,Margin=new Thickness(2),Padding=new Thickness(5),Background=Brush("#20262E"),CornerRadius=new CornerRadius(4)};
    static Viewbox FitLine(ConditionLine line)=>new(){Child=line,StretchDirection=StretchDirection.DownOnly,HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Center};
    void BuildMeasurement(StackPanel page){
        var session=Card(page,"セッション");
        HeaderAction(session,sessionStatus);var bands=new Grid();bands.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});bands.ColumnDefinitions.Add(new());session.Children.Add(bands);
        var status=new UniformGrid{Columns=4};status.RenderTransform=new TranslateTransform(0,2);bands.Children.Add(Backdrop(status));
        for(int i=0;i<4;i++){var item=new StackPanel{VerticalAlignment=VerticalAlignment.Center};item.Children.Add(statusIcons[i]);statusCells[i].Margin=new Thickness(0,3,0,0);statusCells[i].TextWrapping=TextWrapping.NoWrap;statusCells[i].TextAlignment=TextAlignment.Center;item.Children.Add(statusCells[i]);status.Children.Add(item);}
        PaintStatus(null);var conditions=new StackPanel();var cond=Backdrop(conditions);Grid.SetColumn(cond,1);bands.Children.Add(cond);Label(conditions,"計測条件");
        var edit=ActionButton("",()=>EditConditions(false));edit.Content=ProductUi.Icon("pencil",15);edit.ToolTip="計測条件を編集";HeaderAction(conditions,edit);conditions.Children.Add(FitLine(measureConditions));
        Summary(session,metricValues,true);
        measure.Padding=new Thickness(16,5,16,5);measure.Background=Brush("#385F85");measure.Foreground=Brushes.WhiteSmoke;measure.HorizontalAlignment=HorizontalAlignment.Stretch;
        measure.Content="計測開始";measure.IsEnabled=false;measure.Click+=(_,_)=>Measure();session.Children.Add(measure);
        var trends=Card(page,"計測推移");HeaderAction(trends,Eye(4,"バースト収入と時給推移"));GraphHeader(trends,true);
        trends.Children.Add(chart);GraphUsage(trends,true);trends.Children.Add(utilization);
        var amounts=Card(page,"収入内訳");HeaderAction(amounts,liveCorrection=ActionButton("補正",()=>{if(view?.Active==true)OpenIncome(view.Session);}));liveCorrection.IsEnabled=false;amounts.Children.Add(liveIncome);
        var bursts=Card(page,"バースト履歴");var tools=new StackPanel{Orientation=Orientation.Horizontal};
        var historyHeader=new DockPanel();var historyTitle=(TextBlock)bursts.Children[0];bursts.Children.RemoveAt(0);
        DockPanel.SetDock(tools,Dock.Right);historyHeader.Children.Add(tools);var historyHeading=new StackPanel{Orientation=Orientation.Horizontal};
        historyHeading.Children.Add(historyTitle);historyHeading.Children.Add(burstCount);burstCount.Text="全0件";
        burstCount.Margin=new Thickness(8,4,14,4);historyHeader.Children.Add(historyHeading);bursts.Children.Insert(0,historyHeader);
        Label(tools,"オーバーレイ表示数");
        void ChangeRows(int delta){if(prefs.ChangeRows(delta)){RefreshEyes();Save();}}
        tools.Children.Add(fewer=ActionButton("−",()=>ChangeRows(-1)));tools.Children.Add(rowCount);tools.Children.Add(more=ActionButton("＋",()=>ChangeRows(1)));
        var historyEye=Eye(7,"バースト履歴");
        historyEye.Margin=new Thickness(6,2,2,2); // + has a 2 DIP right margin.
        tools.Children.Add(historyEye);
        fewer.ToolTip="オーバーレイのバースト履歴を1件減らす";more.ToolTip="オーバーレイのバースト履歴を1件増やす";
        foreach(var button in new[]{fewer,more}){ToolTipService.SetShowOnDisabled(button,true);button.Width=button.Height=22;button.Padding=new Thickness(0);button.FontSize=12;}rowCount.Width=20;rowCount.TextAlignment=TextAlignment.Center;burstList.ItemsSource=visibleBursts;ReadOnlyBursts(burstList);burstList.Height=108;bursts.Children.Add(burstList);RefreshEyes();
    }
    static TextBlock AxisLabel(string title)=>new(){Text=title,FontSize=12,Foreground=ProductUi.LabelBrush,Margin=new Thickness(4,0,4,0),VerticalAlignment=VerticalAlignment.Center};
    void GraphHeader(Panel host,bool live){
        var band=new Grid{Height=28};host.Children.Add(band);
        Grid.SetIsSharedSizeScope(band,live);
        band.ColumnDefinitions.Add(new(){Width=GridLength.Auto,SharedSizeGroup=live?"AxisTitles":null});
        band.ColumnDefinitions.Add(new(){Width=new GridLength(1,GridUnitType.Star)});
        band.ColumnDefinitions.Add(new(){Width=GridLength.Auto,SharedSizeGroup=live?"AxisTitles":null});
        band.Children.Add(AxisLabel("バースト収入"));
        var right=new StackPanel{Orientation=Orientation.Horizontal};
        right.Children.Add(AxisLabel("時給推移"));right.HorizontalAlignment=HorizontalAlignment.Right;
        Grid.SetColumn(right,2);band.Children.Add(right);
        var middle=new Grid();GraphLegend(middle);
        var fit=new Viewbox{Child=middle,StretchDirection=StretchDirection.DownOnly,Margin=new Thickness(4,0,4,0)};
        Grid.SetColumn(fit,1);band.Children.Add(fit);
    }
    void GraphUsage(Panel host,bool live){
        var row=new Grid();host.Children.Add(row);row.Children.Add(AxisLabel("バースト稼働率"));
        if(live)row.Children.Add(Eye(6,"稼働率バー"));
    }
    static void GraphLegend(Panel host){
        var row=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Center};host.Children.Add(row);
        foreach(var (label,color) in new (string,Brush)[]{("通常",Brushes.CornflowerBlue),("F",BurstStyle.FColor),("アンコール",Brushes.Turquoise),("F＋アンコール",Brushes.Violet)}){
            row.Children.Add(new Border{Width=8,Height=8,Background=color,VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(row.Children.Count==0?0:24,0,6,0)});
            row.Children.Add(new TextBlock{Text=label,VerticalAlignment=VerticalAlignment.Center,Foreground=ProductUi.LabelBrush});
        }
    }
    static void ReadOnlyBursts(DataGrid grid){
        grid.Focusable=false;grid.HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled;grid.VerticalScrollBarVisibility=ScrollBarVisibility.Visible;
        // The history number always needs pointer hits, including ordinary non-fixed rows.
        var row=new Style(typeof(DataGridRow));row.Setters.Add(new Setter(UIElement.FocusableProperty,false));
        grid.RowStyle=row;
        var cells=new Style(typeof(DataGridCell),Application.Current.TryFindResource(typeof(DataGridCell)) as Style);
        cells.Setters.Add(new Setter(UIElement.FocusableProperty,false));grid.CellStyle=cells;
        grid.PreviewMouseLeftButtonDown+=(_,e)=>{
            if(e.OriginalSource is DependencyObject source&&ItemsControl.ContainerFromElement(grid,source) is DataGridRow)e.Handled=true;
        };
    }
    void BuildHistory(StackPanel page){
        sessions.Height=156;sessions.VerticalScrollBarVisibility=ScrollBarVisibility.Visible;sessions.SizeChanged+=(_,_)=>FitColumns();sessions.Loaded+=(_,_)=>FitColumns();sessions.HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled;
        foreach(int i in new[]{2,3}){
            var icon=ProductUi.Icon(i==2?"meseta_boost":"rare_boost",18);
            icon.ToolTip=sessions.Columns[i].Header;sessions.Columns[i].Header=icon;
        }
        var list=Card(page,"保存セッション");var filters=new DockPanel();list.Children.Add(filters);var tools=new WrapPanel();filters.Children.Add(tools);
        sessions.SelectionMode=DataGridSelectionMode.Single;sessions.FocusVisualStyle=null;
        var rowStyle=new Style(typeof(DataGridRow));var selected=new Trigger{Property=DataGridRow.IsSelectedProperty,Value=true};selected.Setters.Add(new Setter(Control.BackgroundProperty,Brush("#384C60")));rowStyle.Triggers.Add(selected);sessions.ClearValue(DataGrid.RowBackgroundProperty);sessions.ClearValue(DataGrid.AlternatingRowBackgroundProperty);rowStyle.Setters.Add(new Setter(Control.BackgroundProperty,Brush("#272D35")));sessions.RowStyle=rowStyle;
        var header=new DockPanel{MinHeight=30};filters.MinHeight=30;var actions=new StackPanel{Orientation=Orientation.Horizontal};DockPanel.SetDock(actions,Dock.Right);header.Children.Add(actions);var title=(TextBlock)list.Children[0];list.Children.RemoveAt(0);DockPanel.SetDock(title,Dock.Left);header.Children.Add(title);historyCount.FontSize=12;historyCount.Margin=new Thickness(6,0,0,0);historyCount.VerticalAlignment=VerticalAlignment.Center;header.Children.Add(historyCount);list.Children.Insert(0,header);
        bulkToggle=ActionButton("一括操作",ToggleBulk);actions.Children.Add(bulkToggle);
        bulkLine=new Border{Height=1,Margin=new Thickness(0,6,0,6),Background=Brush("#37414B"),Visibility=Visibility.Collapsed};list.Children.Add(bulkLine);
        bulkOps=new DockPanel{Margin=new Thickness(0,0,0,12)};list.Children.Add(bulkOps);bulkOps.Visibility=Visibility.Collapsed;
        var right=new StackPanel{Orientation=Orientation.Horizontal};DockPanel.SetDock(right,Dock.Right);historyButtons=right;filterBar=filters;filters.Children.Insert(0,right);
        right.Children.Add(export=ActionButton("JSON出力",Export));right.Children.Add(remove=ActionButton("削除",()=>Delete(false)));
        remove.SetResourceReference(StyleProperty,"DangerButton");
        DockPanel.SetDock(right,Dock.Right);historyRange.Margin=new Thickness(0,0,11,0);
        var checks=new StackPanel{Orientation=Orientation.Horizontal};bulkOps.Children.Add(checks);
        selectAll=ActionButton("全選択",()=>SetBulk(true));clearAll=ActionButton("全解除",()=>SetBulk(false));checks.Children.Add(selectAll);checks.Children.Add(clearAll);checks.Children.Add(selectedCount);
        foreach(var b in new[]{selectAll,clearAll,bulkToggle,export,remove}){b.Height=30;b.Padding=new Thickness(10,2,10,2);b.VerticalAlignment=VerticalAlignment.Center;b.Margin=new Thickness(0,0,b==selectAll?9:0,0);}
        SizeHistoryButtons();selectAll.Width=clearAll.Width=76;selectedCount.Margin=new Thickness(17,0,0,0);selectedCount.VerticalAlignment=VerticalAlignment.Center;
        selectAll.Visibility=clearAll.Visibility=selectedCount.Visibility=Visibility.Collapsed;
        var factory=new FrameworkElementFactory(typeof(CheckBox));factory.SetResourceReference(FrameworkElement.StyleProperty,"BulkCheck");
        factory.SetBinding(CheckBox.IsCheckedProperty,new System.Windows.Data.Binding("Checked"){Mode=System.Windows.Data.BindingMode.OneWay});
        factory.AddHandler(CheckBox.ClickEvent,new RoutedEventHandler((sender,e)=>{if(sender is CheckBox box && box.DataContext is HistoryEntry row){row.Checked=box.IsChecked==true;checkedIds.Check(row.Raw.Id,row.Checked);CountChecked();e.Handled=true;}}));
        selectColumn=new DataGridTemplateColumn{Width=28,CellTemplate=new DataTemplate{VisualTree=factory},Visibility=Visibility.Collapsed};sessions.Columns.Insert(0,selectColumn);
        sessions.SelectionUnit=DataGridSelectionUnit.FullRow;
        sessions.PreviewMouseDown+=(_,e)=>{if(bulk && e.OriginalSource is DependencyObject hit){for(var p=hit;p!=null && p!=sessions;p=VisualTreeHelper.GetParent(p)){if(p is CheckBox)return;if(p is DataGridRow){e.Handled=true;return;}}}};
        historyPage=page;
        historyRange.ItemsSource=new[]{"全期間","直近7日","直近30日"};historyOrder.ItemsSource=new[]{"開始日時の新しい順","開始日時の古い順"};historyRange.SelectedIndex=historyOrder.SelectedIndex=0;
        tools.Children.Add(historyRange);tools.Children.Add(historyOrder);historyRange.SelectionChanged+=(_,_)=>FilterHistory();historyOrder.SelectionChanged+=(_,_)=>FilterHistory();list.Children.Add(sessions);
        sessions.SelectionChanged+=(_,_)=>{if(refreshingSessions)return;if(bulk){if(sessions.SelectedIndex>=0)sessions.SelectedIndex=-1;return;}historyCount.Text=$"{sessions.Items.Count}件";CountChecked();ShowHistory();};
        var detail=Card(page,"セッション詳細");
        var details=new DockPanel();detail.Children.Add(details);var edit=ActionButton("編集",()=>EditConditions(true));DockPanel.SetDock(edit,Dock.Right);details.Children.Add(edit);
        historyText.FontSize=12;historyText.VerticalAlignment=VerticalAlignment.Center;historyText.TextWrapping=TextWrapping.NoWrap;
        details.Children.Add(historyText);historyCondition.VerticalAlignment=VerticalAlignment.Center;details.Children.Add(FitLine(historyCondition));
        Summary(detail,historyMetrics,false);excludeStats.FontSize=12;excludeStats.Foreground=ProductUi.LabelBrush;HeaderAction(detail,excludeStats);excludeStats.Click+=(_,_)=>{if(Selected is {} s){bool skip=excludeStats.IsChecked==true;ctl.EditIncome(s.Id,row=>row with{ExcludeStatistics=skip});}};
        var trend=Card(page,"計測推移");GraphHeader(trend,false);trend.Children.Add(historyChart);
        InstallNavigation(trend);
        GraphUsage(trend,false);trend.Children.Add(historyDuty);
        var amounts=Card(page,"収入内訳");HeaderAction(amounts,ActionButton("補正",()=>OpenIncome(Selected)));amounts.Children.Add(savedIncome);
        ReadOnlyBursts(savedBursts);savedBursts.Height=124;var bursts=Card(page,"バースト履歴");HeaderAction(bursts,savedCount);bursts.Children.Add(savedBursts);
    }
}

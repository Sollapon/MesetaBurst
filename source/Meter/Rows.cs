using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Data;
using System.Windows.Documents;
using Meseta.Measurement;
namespace MesetaOverlayProbe;
internal sealed record BurstEntry(string Attribute,string Participation,string Income,string Kills,string Time,string Nominal,string Start,int Id,Brush Color)
{
    public bool Fixed5 {get;init;}
    public string? ParticipationTip=>Fixed5?ListParticipation.Tip:null;
    public Stretch ParticipationFit=>Fixed5?Stretch.Fill:Stretch.Uniform;
    public static BurstEntry From(Checkpoint s,BurstRecord b)=>new(
        (s.Current!=b.Id&&IncomeCorrections.Eligible(s,b,3)?"■ ":"□ ")+BurstStyle.Attribute(b).Label,
        ListParticipation.Label(s,b),b.Amount.Farming.ToString("N0"),BurstLabels.Kills(s.Specification,b.EstimatedKills),
        BurstLabels.Seconds(b.KnownNs),BurstLabels.Nominal(b.NominalClass),"開始時刻　"+Metrics.Date(b.Start),
        b.Id,BurstStyle.Attribute(b).Color){Fixed5=ListParticipation.Fixed(b)};
}
internal sealed partial class MeterWindow
{
    sealed class IncomePadding : IValueConverter {
        public object Convert(object value,Type target,object parameter,System.Globalization.CultureInfo culture){
            double v=parameter is string?3:2;
            return new Thickness(3,v,LayoutRules.IncomeInset((double)value),v);
        }
        public object ConvertBack(object value,Type target,object parameter,System.Globalization.CultureInfo culture)=>Binding.DoNothing;
    }
    static Binding IncomeBinding(DataGridColumn column,bool heading)=>new(nameof(DataGridColumn.ActualWidth)){
        Source=column,Converter=new IncomePadding(),ConverterParameter=heading?"header":null
    };
    static Viewbox BurstHeading(string title){
        var label=new TextBlock{TextWrapping=TextWrapping.NoWrap};
        if(title.EndsWith("(秒)",StringComparison.Ordinal)){
            label.FontSize=SystemFonts.MessageFontSize;
            label.Inlines.Add(new Run(title[..^3]));
            label.Inlines.Add(new Run("(秒)"){FontSize=label.FontSize*.8,BaselineAlignment=BaselineAlignment.Baseline});
        }else label.Text=title;
        return new Viewbox{StretchDirection=StretchDirection.DownOnly,Child=label};
    }
    static DataGrid Table(params (string Title,string Path,double Size)[] columns){
        var grid=new DataGrid{IsReadOnly=true,CanUserAddRows=false,CanUserDeleteRows=false,CanUserReorderColumns=false,CanUserSortColumns=false,CanUserResizeRows=false,AutoGenerateColumns=false,SelectionUnit=DataGridSelectionUnit.FullRow,
            RowHeight=26,HeadersVisibility=DataGridHeadersVisibility.Column,GridLinesVisibility=DataGridGridLinesVisibility.Horizontal,HorizontalGridLinesBrush=Brush("#37414B"),Background=Brush("#272D35"),RowBackground=Brush("#272D35"),AlternatingRowBackground=Brush("#2A3038"),Foreground=Brushes.WhiteSmoke,BorderThickness=new Thickness(0)};
        var header=new Style(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader));
        header.Setters.Add(new Setter(Control.BackgroundProperty,Brush("#303943")));header.Setters.Add(new Setter(Control.ForegroundProperty,Brush("#B7CDE1")));header.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(4)));
        grid.ColumnHeaderStyle=header;
        foreach(var col in columns){
            var column=new DataGridTextColumn{Header=col.Title,Binding=new Binding(col.Path),Width=new DataGridLength(col.Size,DataGridLengthUnitType.Star)};
            bool number=col.Path is "Income" or "Hourly" or "Boost" or "Rare" || (col.Path=="Time" && col.Size>10);
            bool center=col.Path is "Nominal" or "Kills" or "State" || (col.Path=="Time" && col.Size<10);
            var align=center?HorizontalAlignment.Center:number?HorizontalAlignment.Right:HorizontalAlignment.Left;
            bool burstIncome=col.Path=="Income" && col.Size<10;
            double pad=col.Path is "Hourly" or "Income"?9:3;
            var head=new Style(typeof(System.Windows.Controls.Primitives.DataGridColumnHeader),header);
            head.Setters.Add(new Setter(Control.HorizontalContentAlignmentProperty,align));
            if(!burstIncome)head.Setters.Add(new Setter(Control.PaddingProperty,new Thickness(3,3,pad,3)));
            column.HeaderStyle=head;
            if(number || center || col.Path=="Date" || col.Size<10){
                var fitted=new DataGridTemplateColumn{Header=col.Title,HeaderStyle=head,Width=column.Width};
                if(col.Size<10)fitted.Header=BurstHeading(col.Title);
                if(burstIncome)head.Setters.Add(new Setter(Control.PaddingProperty,IncomeBinding(fitted,true)));
                if(col.Size>=10){
                    var cell=new Style(typeof(TextBlock));
                    cell.Setters.Add(new Setter(FrameworkElement.HorizontalAlignmentProperty,align));
                    cell.Setters.Add(new Setter(FrameworkElement.VerticalAlignmentProperty,VerticalAlignment.Center));
                    cell.Setters.Add(new Setter(FrameworkElement.MarginProperty,new Thickness(3,2,pad,2)));
                    cell.Setters.Add(new Setter(FrameworkElement.ToolTipProperty,new Binding(col.Path)));
                    column.ElementStyle=cell;grid.Columns.Add(column);continue;
                }
                var box=new FrameworkElementFactory(typeof(Viewbox));box.SetValue(Viewbox.StretchDirectionProperty,StretchDirection.DownOnly);
                box.SetValue(FrameworkElement.HorizontalAlignmentProperty,align);box.SetValue(FrameworkElement.MarginProperty,new Thickness(3,2,pad,2));
                if(col.Path is "Participation" or "Id"){
                    // Constrain only the horizontal dimension when a fixed-5 label is too wide.
                    if(col.Path=="Participation")box.SetBinding(Viewbox.StretchProperty,new Binding(nameof(BurstEntry.ParticipationFit)));
                    var cellStyle=new Style(typeof(DataGridCell),Application.Current.TryFindResource(typeof(DataGridCell)) as Style);
                    cellStyle.Setters.Add(new Setter(UIElement.FocusableProperty,false));
                    cellStyle.Setters.Add(new Setter(FrameworkElement.ToolTipProperty,new Binding(col.Path=="Id"?nameof(BurstEntry.Start):nameof(BurstEntry.ParticipationTip))));
                    fitted.CellStyle=cellStyle;
                }
                if(burstIncome)box.SetBinding(FrameworkElement.MarginProperty,IncomeBinding(fitted,false));
                var text=new FrameworkElementFactory(typeof(TextBlock));text.SetBinding(TextBlock.TextProperty,new Binding(col.Path));
                if(col.Path=="Attribute")text.SetBinding(TextBlock.ForegroundProperty,new Binding("Color"));
                box.AppendChild(text);
                fitted.CellTemplate=new DataTemplate{VisualTree=box};grid.Columns.Add(fitted);continue;
            }
            var style=new Style(typeof(TextBlock));style.Setters.Add(new Setter(FrameworkElement.MarginProperty,new Thickness(3,2,3,2)));
            style.Setters.Add(new Setter(TextBlock.TextTrimmingProperty,TextTrimming.CharacterEllipsis));
            style.Setters.Add(new Setter(FrameworkElement.ToolTipProperty,new Binding(col.Path)));
            if(col.Path=="Attribute")style.Setters.Add(new Setter(TextBlock.ForegroundProperty,new Binding("Color")));
            column.ElementStyle=style;grid.Columns.Add(column);
        }
        return grid;
    }
    readonly System.Collections.ObjectModel.ObservableCollection<BurstEntry> visibleBursts=[];
    readonly DataGrid savedBursts=Table(("#","Id",.4),("属性","Attribute",1.4),("状態","Participation",1.03),("収入","Income",1.27),("討伐数","Kills",1),("計測(秒)","Time",.8),("基準(秒)","Nominal",.8));
}

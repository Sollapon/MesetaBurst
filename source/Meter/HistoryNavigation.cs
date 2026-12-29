using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace MesetaOverlayProbe;
internal sealed partial class MeterWindow
{
    readonly HistoryRange range=new();
    readonly StackPanel navigation=new(){Orientation=Orientation.Horizontal,VerticalAlignment=VerticalAlignment.Center};
    readonly TextBlock rangeText=new(){MinWidth=156,TextAlignment=TextAlignment.Center,VerticalAlignment=VerticalAlignment.Center,
        Foreground=ProductUi.LabelBrush,FontSize=12};
    Button earlier=null!,later=null!;
    (long Anchor,double X)? pan;
    void InstallNavigation(StackPanel card)
    {
        Button Arrow(bool forward)
        {
            var button=ActionButton(forward?"›":"‹",()=>MoveRange(forward));
            button.Height=24;button.Width=30;button.FontSize=15;
            button.Padding=new Thickness(0);button.Margin=new Thickness(0);
            button.ToolTip=forward?"60分進む":"60分戻る";
            return button;
        }
        navigation.Children.Add(earlier=Arrow(false));navigation.Children.Add(rangeText);
        navigation.Children.Add(later=Arrow(true));HeaderAction(card,navigation);
        RefreshRange();
        historyChart.MouseLeftButtonDown+=(_,e)=>{
            var point=e.GetPosition(historyChart);
            if(!range.Visible||!historyChart.InPlot(point)||!historyChart.CaptureMouse())return;
            pan=(range.Start,point.X);e.Handled=true;
        };
        historyChart.MouseMove+=(_,e)=>{
            if(pan is not {} origin)return;
            if(e.LeftButton!=MouseButtonState.Pressed){EndPan();return;}
            range.Drag(origin.Anchor,e.GetPosition(historyChart).X-origin.X,historyChart.PlotWidth);
            RefreshRange();e.Handled=true;
        };
        historyChart.MouseLeftButtonUp+=(_,e)=>{if(pan!=null){EndPan();e.Handled=true;}};
        historyChart.LostMouseCapture+=(_,_)=>pan=null;
        historyChart.IsVisibleChanged+=(_,_)=>{if(!historyChart.IsVisible)EndPan();};
        Deactivated+=(_,_)=>EndPan();
        PreviewKeyDown+=(_,e)=>{if(e.Key==Key.Escape&&pan!=null){EndPan();e.Handled=true;}};
    }
    void EndPan(){
        pan=null;
        if(historyChart.IsMouseCaptured)historyChart.ReleaseMouseCapture();
    }
    void MoveRange(bool forward){
        EndPan();range.Move(forward);RefreshRange();
    }
    void SizeHistory(){
        EndPan();var row=Selected;
        range.Select(row?.Id,row?.Elapsed??0);RefreshRange();
    }
    void RefreshRange(){
        navigation.Visibility=range.Visible?Visibility.Visible:Visibility.Collapsed;
        earlier.IsEnabled=range.Left;later.IsEnabled=range.Right;
        rangeText.Text=range.Visible?range.Label:"";
        historyChart.Cursor=range.Visible?Cursors.SizeWE:null;
        historyChart.OffsetNs=range.Start;historyChart.InvalidateVisual();
    }
}

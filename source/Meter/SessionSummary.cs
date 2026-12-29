using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using Meseta.Measurement;
namespace MesetaOverlayProbe;
internal sealed class ConditionLine:StackPanel
{
    sealed class BoostIcon(string key){
        readonly ImageSource normal=ProductUi.IconSource(key+"_tab_normal");
        readonly ImageSource warning=ProductUi.IconSource(key+"_tab_warning");
        internal readonly Image Image=new(){Height=18,Width=149*18d/128,HorizontalAlignment=HorizontalAlignment.Left};
        internal void Show(bool active){
            var source=active?warning:normal;
            if(Image.Source!=source)Image.Source=source;
        }
    }
    readonly BoostIcon mesetaIcon=new("meseta_boost"),rareIcon=new("rare_boost");
    readonly TextBlock area=new(),rank=new(),meseta=new(),rare=new();
    SessionConditions? last;
    public ConditionLine(bool history=false){
        Orientation=Orientation.Horizontal;Margin=new Thickness(12,2,0,2);area.MaxWidth=history?194:157;area.TextTrimming=TextTrimming.CharacterEllipsis;
        Children.Add(area);Children.Add(rank);
        void Boost(BoostIcon icon,string title,TextBlock number){
            // The final 3 DIP of this frame occupy the old right margin.
            var frame=new Border{Width=21,Height=18,Margin=new Thickness(16,0,0,0),Child=icon.Image};
            frame.ToolTip=number.ToolTip=title;Children.Add(frame);Children.Add(number);
        }
        Boost(mesetaIcon,"獲得N-メセタ倍率",meseta);Boost(rareIcon,"レアドロップ倍率",rare);Update(new());
    }
    internal void Update(SessionConditions c,bool mesetaWarning=false,bool rareWarning=false){
        mesetaIcon.Show(mesetaWarning);rareIcon.Show(rareWarning);
        if(last==c)return;last=c;area.Text=(c.Field==""?"—":c.Field);rank.Text=c.Rank is int r?$" R{r}":"";
        area.ToolTip=area.Text;meseta.Text=c.Meseta is decimal m?$"+{m}%":"—";rare.Text=c.Rare is decimal d?$"+{d}%":"—";
    }
}
internal sealed partial class MeterWindow
{
    static DockPanel MetricDock(StackPanel body,string icon){
        var dock=new DockPanel();var mark=ProductUi.Icon(icon,28);mark.Margin=new Thickness(0,0,6,0);
        dock.Children.Add(mark);body.VerticalAlignment=VerticalAlignment.Center;dock.Children.Add(body);return dock;
    }
    void Summary(Panel host,TextBlock[] values,bool live){
        var grid=new UniformGrid{Columns=4};host.Children.Add(grid);
        for(int i=0;i<4;i++){
            var body=new StackPanel();grid.Children.Add(Backdrop(MetricDock(body,new[]{"meseta","hour","clock","duty"}[i])));var line=new DockPanel();body.Children.Add(line);
            if(live){var eye=Eye(i,Metrics.Labels[i]);eye.RenderTransform=new TranslateTransform(4,-4);DockPanel.SetDock(eye,Dock.Right);line.Children.Add(eye);}
            line.Children.Add(new Viewbox{StretchDirection=StretchDirection.DownOnly,HorizontalAlignment=HorizontalAlignment.Left,Child=new TextBlock{Text=Metrics.Labels[i],Margin=new Thickness(0),VerticalAlignment=VerticalAlignment.Center,FontSize=12,Foreground=ProductUi.LabelBrush}});
            var value=values[i];value.FontWeight=FontWeights.SemiBold;value.Foreground=Brush("#E5EDF5");value.TextWrapping=TextWrapping.NoWrap;value.Margin=new Thickness(0);
            body.Children.Add(new Viewbox{Child=value,Margin=new Thickness(12,0,0,0),StretchDirection=StretchDirection.DownOnly,HorizontalAlignment=HorizontalAlignment.Left});
        }
    }
}

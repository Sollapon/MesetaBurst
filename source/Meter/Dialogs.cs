using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace MesetaOverlayProbe;
internal static class Dialogs
{
    static (Window Window, StackPanel Body) Create(Window? owner,string title){
        var w=new Window{Title=title,Width=420,SizeToContent=SizeToContent.Height,ResizeMode=ResizeMode.NoResize,ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterScreen};
        if(owner?.IsVisible==true){w.Owner=owner;w.WindowStartupLocation=WindowStartupLocation.CenterOwner;}
        ProductUi.Theme(w);var body=new StackPanel{Margin=new Thickness(22)};w.Content=body;return(w,body);
    }
    internal static MessageBoxResult Show(string message)=>Show(null,message);
    internal static MessageBoxResult Show(Window? owner,string message,string title="MesetaBurst",MessageBoxButton buttons=MessageBoxButton.OK,MessageBoxImage image=MessageBoxImage.None,MessageBoxResult fallback=MessageBoxResult.None,bool delete=false){
        var (w,body)=Create(owner,title);
        body.Children.Add(new TextBlock{Text=message,TextWrapping=TextWrapping.Wrap});
        var actions=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,16,0,0)};body.Children.Add(actions);
        bool confirm=buttons!=MessageBoxButton.OK;var result=buttons==MessageBoxButton.YesNo?MessageBoxResult.No:MessageBoxResult.Cancel;
        var yes=new Button{Content=buttons==MessageBoxButton.YesNo?"はい":"OK",IsDefault=!confirm,Margin=new Thickness(3)};
        if(delete){yes.Content="削除";yes.SetResourceReference(FrameworkElement.StyleProperty,"DangerButton");}
        yes.Click+=(_,_)=>{result=buttons==MessageBoxButton.YesNo?MessageBoxResult.Yes:MessageBoxResult.OK;w.DialogResult=true;};actions.Children.Add(yes);
        if(confirm){var cancel=new Button{Content=buttons==MessageBoxButton.YesNo?"いいえ":"キャンセル",IsDefault=true,IsCancel=true,Margin=new Thickness(3)};actions.Children.Add(cancel);w.Loaded+=(_,_)=>cancel.Focus();}
        w.ShowDialog();return result;
    }
    internal static string? Color(Window owner,string initial){
        var (dialog,selected)=ColorEditor(owner,initial);
        return dialog.ShowDialog()==true?selected():null;
    }
    internal static (Window Window,Func<string> Selected) ColorEditor(Window owner,string initial){
        var(w,body)=Create(owner,"外周色");var swatch=new Border{Height=32};body.Children.Add(swatch);
        var rgb=(Color)ColorConverter.ConvertFromString(initial);var sliders=new List<Slider>();
        string Selected()=>"#"+string.Concat(sliders.Select(s=>((int)s.Value).ToString("X2")));
        var value=new TextBlock();body.Children.Add(value);
        foreach(var (name,n) in new[]{("赤",rgb.R),("緑",rgb.G),("青",rgb.B)}){
            body.Children.Add(new TextBlock{Text=name});var s=new Slider{Maximum=255,Value=n,TickFrequency=1,IsSnapToTickEnabled=true};sliders.Add(s);body.Children.Add(s);
            s.ValueChanged+=(_,_)=>{value.Text=Selected();swatch.Background=new SolidColorBrush((Color)ColorConverter.ConvertFromString(value.Text));};
        }
        value.Text=initial;swatch.Background=new SolidColorBrush(rgb);
        var row=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Right};body.Children.Add(row);
        var ok=new Button{Content="OK",IsDefault=true};row.Children.Add(ok);ok.Click+=(_,_)=>w.DialogResult=true;
        row.Children.Add(new Button{Content="キャンセル",IsCancel=true});return (w,Selected);
    }
}

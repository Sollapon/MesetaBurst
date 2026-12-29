using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;

namespace MesetaOverlayProbe;

// Let WPF select the owner (including disabled targets). Using a dedicated popup avoids
// the system ToolTip fade. The graph can change its text without restarting the timer.
internal static class HoverTips
{
    const int Delay=500,Duration=10000;
    static Action? dismiss;
    static FrameworkElement? current;
    internal static void Clear(FrameworkElement target){
        if(current==target)dismiss?.Invoke();
        // Removing the WPF owner also invalidates a pending opening.
        ToolTipService.SetIsEnabled(target,false);
        target.ToolTip=null;
        ToolTipService.SetIsEnabled(target,true);
    }
    internal static void Install(Application app){
        app.Resources.MergedDictionaries.Add(new ResourceDictionary{Source=new Uri("/MesetaBurst;component/Hover.xaml",UriKind.Relative)});
        ToolTipService.InitialShowDelayProperty.OverrideMetadata(typeof(FrameworkElement),new FrameworkPropertyMetadata(Delay));
        ToolTipService.BetweenShowDelayProperty.OverrideMetadata(typeof(FrameworkElement),new FrameworkPropertyMetadata(0));
        ToolTipService.ShowDurationProperty.OverrideMetadata(typeof(FrameworkElement),new FrameworkPropertyMetadata(Duration));
        EventManager.RegisterClassHandler(typeof(FrameworkElement),ToolTipService.ToolTipOpeningEvent,new ToolTipEventHandler(Opening));
    }
    static void Opening(object sender,ToolTipEventArgs e){
        if(e.Handled||sender is not FrameworkElement owner)return;
        if(owner.ToolTip==null){e.Handled=true;return;}
        e.Handled=true;dismiss?.Invoke();current=owner;
        var content=new ContentControl{Style=(Style)Application.Current.FindResource("SharedHover"),Focusable=false};
        var source=owner.ToolTip as ToolTip;
        content.SetBinding(ContentControl.ContentProperty,new Binding(source==null?"ToolTip":"Content"){Source=(object?)source??owner});
        var popup=new Popup{PlacementTarget=owner,Placement=PlacementMode.Mouse,AllowsTransparency=true,
            PopupAnimation=PopupAnimation.None,IsHitTestVisible=false,Focusable=false,StaysOpen=true,Child=content};
        var window=Window.GetWindow(owner);
        var timer=new DispatcherTimer{Interval=TimeSpan.FromMilliseconds(Duration)};
        void Hide(object? o,EventArgs args){
            timer.Stop();popup.IsOpen=false;dismiss=null;current=null;
            owner.MouseLeave-=Hide;owner.Unloaded-=Hide;owner.PreviewMouseDown-=Hide;
            owner.IsVisibleChanged-=Visibility;
            if(window!=null){window.Deactivated-=Hide;window.PreviewKeyDown-=Hide;}
        }
        void Visibility(object o,DependencyPropertyChangedEventArgs args){if(!owner.IsVisible)Hide(o,EventArgs.Empty);}
        dismiss=()=>Hide(null,EventArgs.Empty);
        owner.MouseLeave+=Hide;owner.Unloaded+=Hide;owner.PreviewMouseDown+=Hide;
        owner.IsVisibleChanged+=Visibility;
        if(window!=null){window.Deactivated+=Hide;window.PreviewKeyDown+=Hide;}
        timer.Tick+=Hide;popup.IsOpen=true;timer.Start();
    }
}

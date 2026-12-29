using Meseta.Measurement;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;

namespace MesetaOverlayProbe;

internal sealed class OverlayWindow : Window
{
    private readonly TextBlock[] values = new TextBlock[Metrics.Labels.Count];
    private readonly FrameworkElement[] rows = new FrameworkElement[Metrics.Labels.Count];
    private readonly Border surface;
    private readonly StackPanel panel;
    private readonly TextBlock editHint;
    private readonly WindowInteropHelper interop;
    private bool editing;
    private PixelPoint? dragOrigin;

    internal event Action<int, int>? DragMoved;
    internal event Action? DragStarted;
    internal event Action? DragFinished;

    internal nint Handle => interop.Handle;

    internal OverlayWindow()
    {
        Title = "メセタ オーバーレイ";
        WindowStyle = WindowStyle.None;
        WindowStartupLocation = WindowStartupLocation.Manual;
        ResizeMode = ResizeMode.NoResize;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ShowActivated = false;
        ShowInTaskbar = false;
        Topmost = true;
        SizeToContent = SizeToContent.WidthAndHeight;

        panel = new StackPanel { Margin = new Thickness(11, 8, 11, 8) };
        editHint = new TextBlock
        {
            Text = "ドラッグで移動",
            Foreground = Brushes.Khaki,
            Margin = new Thickness(0, 0, 0, 4),
            Visibility = Visibility.Collapsed
        };
        panel.Children.Add(editHint);

        // Reserve space for every status, including both 149:128 boost images at 18 DIP high.
        var top=new DockPanel{MinWidth=2*(18+5)+2*(21+5)+14+18,Height=22,LastChildFill=false};
        top.Name="OverlayNotifications";
        panel.Children.Add(top);
        var handle=new System.Windows.Controls.Primitives.UniformGrid{Rows=3,Columns=2,Width=18,Height=20,Background=Brushes.Transparent};
        for(int i=0;i<6;i++)handle.Children.Add(new System.Windows.Shapes.Ellipse{Width=3,Height=3,Fill=Brushes.LightSteelBlue});handle.ToolTip="ドラッグで移動";
        DockPanel.SetDock(handle,Dock.Right);handle.Margin=new Thickness(14,0,0,0);top.Children.Add(handle);dragHandle=handle;
        handle.Name="OverlayGrip";
        pseWarning.Name="OverlayPse";
        logWarning.Name="OverlayLog";
        mesetaWarning.Name="OverlayMeseta";
        rareWarning.Name="OverlayRare";
        mesetaWarning.Width=rareWarning.Width=21;
        foreach(var warning in new[]{rareWarning,mesetaWarning,logWarning,pseWarning}){
            DockPanel.SetDock(warning,Dock.Right);warning.Margin=new Thickness(5,0,0,0);
            warning.IsHitTestVisible=false;top.Children.Add(warning);warning.Visibility=Visibility.Collapsed;
        }
        var tiles=new System.Windows.Controls.Primitives.UniformGrid{Columns=2};
        panel.Children.Add(tiles);
        foreach(int index in new[]{0,2,1,3}){
            var row=new StackPanel{Orientation=Orientation.Horizontal,Margin=new Thickness(3),MinWidth=120};
            row.Children.Add(ProductUi.Icon(new[]{"meseta","hour","clock","duty"}[index],20));
            values[index]=new TextBlock{FontSize=17,Foreground=Brushes.WhiteSmoke,Margin=new Thickness(6,0,0,0)};
            row.Children.Add(values[index]);rows[index]=row;tiles.Children.Add(row);
        }
        panel.Children.Add(chart);panel.Children.Add(usage);panel.Children.Add(burstRows);
        surface = new Border
        {
            Margin = new Thickness(4),
            Background = new SolidColorBrush(Color.FromArgb(174, 10, 16, 26)),
            BorderBrush = new SolidColorBrush(Color.FromArgb(160, 157, 174, 194)),
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(7),
            Child = panel,
            Focusable = false
        };
        Content = surface;
        surface.MouseLeftButtonDown += OnDragStart;
        surface.MouseMove += OnDragMove;
        surface.MouseLeftButtonUp += (_, e) =>
        {
            if (dragOrigin is null)
                return;
            CancelDrag();
            e.Handled = true;
        };
        surface.LostMouseCapture += (_, _) =>
        {
            if (dragOrigin is null)
                return;
            dragOrigin = null;
            DragFinished?.Invoke();
        };

        interop = new WindowInteropHelper(this);
        DragGrip? grip=null;
        void Position()=>grip?.Align(dragHandle);
        IsVisibleChanged+=(_,_)=>{
            if(IsVisible){grip??=new DragGrip(this,()=>DragFinished?.Invoke());grip.Show();Dispatcher.InvokeAsync(()=>{RecoverPosition();Position();},System.Windows.Threading.DispatcherPriority.Loaded);}
            else grip?.Hide();
        };
        LayoutUpdated+=(_,_)=>Position();LocationChanged+=(_,_)=>Position();
        SourceInitialized += (_, _) =>
        {
            HwndSource.FromHwnd(Handle)?.AddHook(HandleNativeMessage);
            NativeWindow.SetOverlayStyles(Handle,false);
        };
    }

    readonly TrendChart chart=new(),usage=new(true);
    readonly StackPanel burstRows=new(){Width=207,Name="OverlayHistory",HorizontalAlignment=HorizontalAlignment.Left};
    readonly Image logWarning=ProductUi.Icon("log-warning"),pseWarning=ProductUi.Icon("pse-warning");
    readonly Image mesetaWarning=ProductUi.Icon("meseta_boost_tab_warning"),rareWarning=ProductUi.Icon("rare_boost_tab_warning");
    readonly FrameworkElement dragHandle;
    internal void Configure(Preferences p){
        usage.NormalBrush=new SolidColorBrush((Color)ColorConverter.ConvertFromString(p.Colors[1]));usage.BurstBrush=new SolidColorBrush((Color)ColorConverter.ConvertFromString(p.Colors[2]));
        for(int i=0;i<4;i++)SetFieldVisibility(i,p.Visible[i]);
        chart.Visibility=p.Chart?Visibility.Visible:Visibility.Collapsed;
        usage.Visibility=p.Visible[6]?Visibility.Visible:Visibility.Collapsed;
        burstRows.Height=p.HistoryVisible?p.Rows*21:0;
        burstRows.Visibility=p.HistoryVisible?Visibility.Visible:Visibility.Collapsed;
        SetScale(p.Scale);
    }
    internal void ShowState(MeterView v,Preferences p,bool suppressPse=false,bool stopped=false){
        var s=v.Active?v.Session:null;
        Render(Metrics.Format(s));
        var color=(Color)ColorConverter.ConvertFromString(p.Colors[!v.Active?0:s?.Current==null&&s?.YellowCandidate!=true?1:2]);
        surface.BorderBrush=new SolidColorBrush(color);surface.BorderThickness=new Thickness(4);
        chart.Update(s,p.Chart,p.Chart);usage.Update(s);
        logWarning.Visibility=v.LogWarning?Visibility.Visible:Visibility.Collapsed;
        pseWarning.Visibility=v.ScreenWarning&&!suppressPse?Visibility.Visible:Visibility.Collapsed;
        mesetaWarning.Visibility=!stopped&&s?.MesetaWarning==true?Visibility.Visible:Visibility.Collapsed;
        rareWarning.Visibility=!stopped&&s?.RareWarning==true?Visibility.Visible:Visibility.Collapsed;
        if(!p.HistoryVisible || p.Rows==0)return;
        burstRows.Children.Clear();
        if(s!=null)foreach(var b in s.Bursts.Where(b=>b.End!=null||b.Id==s.Current).OrderByDescending(b=>b.Id==s.Current).ThenByDescending(b=>b.Start).Take(p.Rows)){
            var row=new StackPanel{Orientation=Orientation.Horizontal,Height=21,HorizontalAlignment=HorizontalAlignment.Left};burstRows.Children.Add(row);var rowColor=BurstStyle.Attribute(b).Color;
            bool solid=s.Current!=b.Id&&IncomeCorrections.Eligible(s,b,3);
            row.Children.Add(new Border{Width=9,Height=9,Margin=new Thickness(2,0,6,0),Background=solid?rowColor:Brushes.Transparent,BorderBrush=rowColor,BorderThickness=new Thickness(1.5)});
            void Field(string text,int width,bool income=false,bool right=false){
                var label=new TextBlock{Text=text,Foreground=income?Brushes.WhiteSmoke:Brushes.LightSteelBlue,
                    FontWeight=income?FontWeights.SemiBold:FontWeights.Normal};
                row.Children.Add(new Border{Width=width,Child=new Viewbox{Child=label,
                    HorizontalAlignment=right?HorizontalAlignment.Right:HorizontalAlignment.Left,
                    StretchDirection=StretchDirection.DownOnly,Margin=new Thickness(0,0,8,0)}});
            }
            Field(b.Amount.Farming.ToString("N0"),87,true);
            Field(BurstLabels.Seconds(b.KnownNs),48);
            Field(BurstLabels.Kills(s.Specification,b.EstimatedKills),55,right:true);
        }
    }
    internal void RecoverPosition()=>Placement.KeepGrip(this,dragHandle);
    internal void InitializeHandle() => interop.EnsureHandle();

    internal void SetEditing(bool enabled)
    {
        if (enabled == editing)
            return;

        if (Handle != 0)
            NativeWindow.SetOverlayStyles(Handle, enabled);
        editing = enabled;

        if (!enabled)
            CancelDrag();

        editHint.Visibility = enabled ? Visibility.Visible : Visibility.Collapsed;
        surface.Cursor = enabled ? Cursors.SizeAll : null;
    }

    internal void Render(string[] fields)
    {
        for (int index = 0; index < values.Length; index++)
            values[index].Text = fields[index];
    }

    internal void SetFieldVisibility(int index, bool visible) =>
        rows[index].Visibility = visible ? Visibility.Visible : Visibility.Collapsed;



    internal void SetScale(double multiplier) => panel.LayoutTransform = new ScaleTransform(multiplier, multiplier);

    internal void CancelDrag()
    {
        if (dragOrigin is null)
            return;

        dragOrigin = null;
        if (surface.IsMouseCaptured)
            surface.ReleaseMouseCapture();
        DragFinished?.Invoke();
    }

    private nint HandleNativeMessage(nint handle, int message, nint wParam, nint lParam, ref bool handled)
    {
        const int mouseActivate = 0x0021;

        const int doNotActivate = 3;
        if(message==mouseActivate){handled=true;return doNotActivate;}
        return 0;
    }

    private void OnDragStart(object sender, MouseButtonEventArgs e)
    {
        if (!NativeWindow.TryGetCursor(out PixelPoint position) || !surface.CaptureMouse())
            return;

        dragOrigin = position;
        DragStarted?.Invoke();
        e.Handled = true;
    }

    private void OnDragMove(object sender, MouseEventArgs e)
    {
        if (dragOrigin is not PixelPoint origin || !NativeWindow.TryGetCursor(out PixelPoint cursor))
            return;

        if (e.LeftButton != MouseButtonState.Pressed)
        {
            CancelDrag();
            return;
        }

        DragMoved?.Invoke(cursor.X - origin.X, cursor.Y - origin.Y);
        e.Handled = true;
    }
}

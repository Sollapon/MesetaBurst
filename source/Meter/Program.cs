using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Shell;
using System.Runtime.InteropServices;
using Meseta.Measurement;
namespace MesetaOverlayProbe;

internal static class Metrics
{
    internal static IReadOnlyList<string> Labels {get;}=["総収入","総合時給","経過時間","バースト稼働率"];
    internal static string Duration(long ns)=>TimeSpan.FromTicks(ns/100).ToString(@"d\.hh\:mm\:ss").TrimStartDay();
    private static string TrimStartDay(this string t)=>t.StartsWith("0.")?t[2..]:t;
    internal static string Status(string? s)=>s switch{"complete"=>"確定","interrupted"=>"中断","active"=>"計測中",_=>"待機"};
    internal static string[] Format(Checkpoint? s)=>[s?.Total.Farming.ToString("N0")??"—",s?.Hourly is long hourly?$"{hourly:N0}/h":"—",s==null?"—":Duration(s.Elapsed),s==null?"—":Ratio(s.BurstNs,s.Elapsed)];
    internal static string Class(int? c)=>c switch {>0=>c+"秒",0=>"その他",_=>"推定不能"};
    internal static string Date(long n)=>DateTimeOffset.FromUnixTimeMilliseconds(n/1000000).LocalDateTime.ToString("yyyy/MM/dd HH:mm:ss");
    internal static string Ratio(decimal n,decimal d)=>d>0?$"{n/d:P1}":"—";
    internal static string Rate(decimal n,decimal d)=>HourlyRate.Rounded(n,d)?.ToString("N0")??"—";
    internal static string Duration(decimal ns)=>ns<0||ns>long.MaxValue?"—":Duration((long)ns);
}
internal sealed partial class MeterWindow:Window
{
    readonly OverlayWindow overlay=new();
    readonly TabControl tabs=new();
    readonly TextBlock historyText=Text();
    readonly ConditionLine measureConditions=new(),historyCondition=new(true);
    readonly TrendChart chart=new(){Height=147,Axes=true},historyChart=new(){Height=112,Axes=true,FullPeriod=true,AxisEnd="終了"};
    readonly ComboBox period=new();
    readonly ComboBox filterField=new(),filterRank=new(),filterMeseta=new(),filterRare=new(),filterTag=new();



    readonly Button measure=new(),pin=new();
    readonly Controller ctl;
    readonly Preferences prefs;
    SessionConditions draft=new();
    List<Checkpoint> records=[];
    MeterView? view;
    readonly MeasurementDisplay displayLights=new();
    bool suppressPse;
    bool closing,allowed,ready,starting,deferClose;
    static string SettingsPath=>Path.Combine(Controller.Folder,"settings.json");
    static Brush Brush(string color)=>new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
    static TextBlock Text(double size=14)=>new(){FontSize=size,TextWrapping=TextWrapping.Wrap,Foreground=Brushes.WhiteSmoke,Margin=new Thickness(2,4,2,4)};
    static Button ActionButton(string title,Action act){
        var b=new Button{Content=title,Margin=new Thickness(2),Padding=new Thickness(10,5,10,5),HorizontalAlignment=HorizontalAlignment.Left};
        b.Click+=(_,_)=>act();return b;
    }
    static StackPanel Card(Panel parent,string title){
        var inner=new StackPanel();var h=Text(15);h.Text=title;h.Foreground=Brushes.LightSteelBlue;inner.Children.Add(h);
        parent.Children.Add(new Border{Background=Brush("#272D35"),CornerRadius=new CornerRadius(6),Margin=new Thickness(0,0,0,8),Padding=new Thickness(12,7,12,7),Child=inner});return inner;
    }
    StackPanel Page(string title){
        StackPanel p=title switch {
            "計測"=>new SessionPage(null,burstList),
            "履歴"=>new SessionPage(sessions,savedBursts),
            _=>new StackPanel()
        };
        p.Margin=new Thickness(14);
        ScrollViewer viewport=p is SessionPage page?new SessionViewport(page):new ScrollViewer();
        viewport.Content=p;
        viewport.VerticalScrollBarVisibility=ScrollBarVisibility.Auto;
        viewport.HorizontalScrollBarVisibility=ScrollBarVisibility.Disabled;
        viewport.Background=Brush("#1E2329");
        tabs.Items.Add(new TabItem{Header=title,Content=title is "統計" or "比較" ? StatisticsViewport(title,viewport) : viewport});
        return p;
    }
    static void HeaderAction(StackPanel section, FrameworkElement control){
        var title=(TextBlock)section.Children[0];section.Children.RemoveAt(0);
        var header=new DockPanel();DockPanel.SetDock(control,Dock.Right);header.Children.Add(control);header.Children.Add(title);section.Children.Insert(0,header);
    }
    static void Label(Panel p,string t){var l=Text();l.Foreground=ProductUi.LabelBrush;l.Text=t;p.Children.Add(l);}
    void Save(StartAudit? audit=null){
        if(restoring||deleting||restart||ScreenshotFolder!=null)return;
        void Persist()=>Meseta.Storage.SessionStore.Atomic(SettingsPath,JsonSerializer.SerializeToUtf8Bytes(prefs));
        try{if(audit==null)Persist();else audit.Time("settings",()=>{Persist();return true;});}
        catch(Exception e) when(e is IOException or UnauthorizedAccessException){Dialogs.Show(this,e.Message);}
        utilization.NormalBrush=historyDuty.NormalBrush=Brush(prefs.Colors[1]);utilization.BurstBrush=historyDuty.BurstBrush=Brush(prefs.Colors[2]);overlay.Configure(prefs);RefreshOverlay();
    }
    // Settings and window changes may also redraw the overlay between worker updates.
    void RefreshOverlay(bool? suppress=null){
        if(view!=null){
            suppressPse=suppress??MeasurementDisplay.SuppressPse(view,SessionClock.Counter(TimeProvider.System));
            PaintStatus(view,suppressPse);
        }
        if(!ready)return;
        bool visible=prefs.Enabled&&view?.GameWindowShown==true;
        if(visible&&!overlay.IsVisible){overlay.Show();overlay.RecoverPosition();}else if(!visible&&overlay.IsVisible)overlay.Hide();
        if(visible&&view!=null)overlay.ShowState(view,prefs,suppressPse,displayLights.Stopped(view));
    }
    internal MeterWindow(Preferences loaded){
        ProductUi.Theme(this);Icon=ProductUi.Icon("app").Source;Title="MesetaBurst "+typeof(MeterWindow).Assembly.GetName().Version?.ToString(3)+" β";Width=Math.Min(744,SystemParameters.WorkArea.Width);Height=Math.Min(994,SystemParameters.WorkArea.Height);MinWidth=570;MinHeight=420;Background=Brush("#1E2329");
        prefs=loaded;
        if(prefs.Rows==0){prefs.HistoryVisible=false;prefs.Rows=2;}
        ctl=new(v=>Dispatcher.InvokeAsync(()=>{if(ScreenshotFolder==null){
            if(v.First is not {} a){Update(v);return;}
            var ui=a.Mark("ui.begin",since:v.Queued);
            try{Update(v);}catch(Exception ex){a.Mark("ui.failed",ex.GetType().Name,ui);throw;}
            var applied=a.Mark("ui.applied",since:ui);
            void Drawing(object? sender,EventArgs args){
                CompositionTarget.Rendering-=Drawing;
                a.Mark("ui.render",since:applied);
                ctl?.FirstRendered();
            }
            CompositionTarget.Rendering+=Drawing;
        }}),rows=>Dispatcher.InvokeAsync(()=>{if(ScreenshotFolder==null)Load(rows);}),msg=>Dispatcher.InvokeAsync(()=>{closing=false;if(restoring && ctl?.RecoveryBlocked!=true){restoring=false;IsEnabled=true;}measure.IsEnabled=view?.Active==true||view?.GameConnected==true;SupportLog.Add(msg);Dialogs.Show(this,msg);}));
        WindowChrome.SetWindowChrome(this,new WindowChrome{CaptionHeight=40,GlassFrameThickness=new Thickness(0),ResizeBorderThickness=new Thickness(6),CornerRadius=new CornerRadius(0),UseAeroCaptionButtons=false});
        var root=new DockPanel();Content=root;
        var bar=new DockPanel{Height=38,Background=Brush("#181D22"),LastChildFill=true};DockPanel.SetDock(bar,Dock.Top);root.Children.Add(bar);
        void TitleButton(Button b,string label,Action act){
            b.Content=ProductUi.Icon(label switch{"×"=>"close","□"=>"square","─"=>"minus",_=>"pin"});b.MinWidth=40;b.SetResourceReference(StyleProperty,"CaptionButton");
            b.Tag=label=="×"?"Close":"Caption";
            System.Windows.Automation.AutomationProperties.SetName(b,label switch{"×"=>"閉じる","□"=>"最大化","─"=>"最小化",_=>"最前面"});
            WindowChrome.SetIsHitTestVisibleInChrome(b,true);DockPanel.SetDock(b,Dock.Right);bar.Children.Add(b);b.Click+=(_,_)=>act();
        }
        var maximize=new Button();TitleButton(new(),"×",Close);TitleButton(maximize,"□",()=>WindowState=WindowState==WindowState.Maximized?WindowState.Normal:WindowState.Maximized);
        TitleButton(new(),"─",()=>WindowState=WindowState.Minimized);
        TitleButton(pin,"📌",()=>{Topmost=prefs.Pinned=!prefs.Pinned;PinColor();Save();});Topmost=prefs.Pinned;PinColor();
        StateChanged+=(_,_)=>{
            bool restore=WindowState==WindowState.Maximized;
            maximize.Content=restore?new System.Windows.Shapes.Path{
                Stroke=Brush("#B7CDE1"),StrokeThickness=1.3,
                Data=Geometry.Parse("M 3,3 L 3,0 13,0 13,10 10,10 M 0,3 L 10,3 10,13 0,13 Z")
            }:ProductUi.Icon("square");
            System.Windows.Automation.AutomationProperties.SetName(maximize,restore?"元に戻す":"最大化");
        };
        mainGrip=Text(17);var brand=mainGrip;brand.Text="  "+Title;brand.VerticalAlignment=VerticalAlignment.Center;bar.Children.Add(brand);
        StateChanged+=(_,_)=>{if(WindowState==WindowState.Normal)Dispatcher.InvokeAsync(()=>Placement.KeepGrip(this,brand),System.Windows.Threading.DispatcherPriority.Loaded);};
        root.Children.Add(tabs);tabs.Background=Background;
        BuildMeasurement(Page("計測"));BuildHistory(Page("履歴"));BuildStats(Page("統計"));BuildComparison(Page("比較"));BuildSettings(Page("設定"));
        tabs.SelectionChanged+=(_,e)=>{if(e.OriginalSource==tabs&&tabs.SelectedIndex==1)RevealSelected();if(e.OriginalSource==tabs&&tabs.SelectedIndex is 2 or 3)ShowStats();if(e.OriginalSource==tabs&&tabs.SelectedIndex==0&&view is {} latest){view=null;Update(latest);}};
        overlay.Left=prefs.Left;overlay.Top=prefs.Top;utilization.NormalBrush=historyDuty.NormalBrush=Brush(prefs.Colors[1]);utilization.BurstBrush=historyDuty.BurstBrush=Brush(prefs.Colors[2]);overlay.Configure(prefs);
        Placement.InitializeMain(this,prefs);
        void RecoverPosition(){Placement.KeepGrip(this,brand);overlay.RecoverPosition();}
        SourceInitialized+=(_,_)=>HwndSource.FromHwnd(new WindowInteropHelper(this).Handle)?.AddHook((nint hwnd,int msg,nint wp,nint lp,ref bool handled)=>{
            if(msg is 0x7e or 0x2e0 or 0x232 || (msg==0x1a && wp==0x2f))Dispatcher.InvokeAsync(RecoverPosition,System.Windows.Threading.DispatcherPriority.Loaded);return 0;});
        int left=0,top=0;overlay.DragStarted+=()=>{NativeWindow.GetWindowRect(overlay.Handle,out var r);left=r.Left;top=r.Top;};
        overlay.DragMoved+=(x,y)=>NativeWindow.MoveOverlay(overlay.Handle,left+x,top+y);
        overlay.DragFinished+=()=>{overlay.RecoverPosition();prefs.Left=overlay.Left;prefs.Top=overlay.Top;Save();};
        Loaded+=(_,_)=>{overlay.InitializeHandle();ready=true;RefreshOverlay();RecoverPosition();
            if(ScreenshotFolder==null)AutomaticBackup();else Dispatcher.InvokeAsync(async()=>await CaptureScreens());
        };Closing+=(_,e)=>{
            ctl.Prefetch.Cancel("exit");
            if(allowed)return;
            e.Cancel=true;
            if(!deferClose&&!closing){exitAttempt=attempt;ctl.BindExit(exitAttempt);}
            StartAudit.Exit(exitAttempt,deferClose?"exit.resume":"exit.request");
            if(restoring||deleting||closing){StartAudit.Exit(exitAttempt,"exit.busy");return;}
            if(starting){deferClose=true;ctl.CancelPendingStart();StartAudit.Exit(exitAttempt,"exit.deferred");return;}
            deferClose=false;
            if(view?.Active==true && !view.Draining && !view.Saving.Contains("再試行")){
                StartAudit.Exit(exitAttempt,"exit.confirm");
                if(Dialogs.Show(this,"計測を中断して終了しますか？ 未回収の遅延ログが失われる場合があります。","MesetaBurst",MessageBoxButton.OKCancel)!=MessageBoxResult.OK){StartAudit.Exit(exitAttempt,"exit.declined");return;}
            }
            StartAudit.Exit(exitAttempt,"exit.accepted");
            if(!restart&&ScreenshotFolder==null){_=SettingsBytes();Save();}
            closing=true;StopMeasurement(true);
        };
        StateChanged+=(_,_)=>{if(WindowState!=WindowState.Minimized&&view is {} latest){view=null;Update(latest);}};
        _=Finish();
    }
    async Task Finish()
    {
        await ctl.Finished;
        await Dispatcher.InvokeAsync(() =>
        {
            if (ctl.StartupConflict is {} conflict)
                Dialogs.Show(this, SafeLaunch.StartupMessage(conflict));
            allowed = true;
            overlay.Close();
            Close();
        });
    }
    internal void AfterRender(long builtMs){
        if(ScreenshotFolder!=null)return;
        ctl.Prefetch.Rendered(builtMs,Program.Startup.ElapsedTicks);
        void CheckReady(){
            if(!IsLoaded||closing||allowed||Dispatcher.HasShutdownStarted)return;
            if(!IsEnabled){IsEnabledChanged+=Enabled;return;}
            ctl.Prefetch.Ready(Program.Startup.ElapsedTicks);
        }
        void Enabled(object sender,DependencyPropertyChangedEventArgs args){
            if(!IsEnabled)return;
            IsEnabledChanged-=Enabled;
            Dispatcher.InvokeAsync(CheckReady,System.Windows.Threading.DispatcherPriority.ContextIdle);
        }
        Dispatcher.InvokeAsync(CheckReady,System.Windows.Threading.DispatcherPriority.ContextIdle);
    }
    internal bool RestartRequested=>restart;
    readonly TextBlock mainGrip;
    void PinColor(){
        pin.Tag=prefs.Pinned?"Pinned":"Caption";
        pin.ToolTip=prefs.Pinned?"最前面表示を解除":"常に最前面に表示";
    }
    Checkpoint? Selected=>(sessions.SelectedItem as HistoryEntry)?.Raw;
    IncomeWindowEditor? editor;
    void OpenIncome(Checkpoint? s){
        if(s==null){Dialogs.Show(this,"対象セッションがありません。");return;}
        editor=new IncomeWindowEditor(s,ctl){Owner=this};
        try{editor.ShowDialog();}finally{editor=null;}
    }
    static string Conditions(SessionConditions c)=>string.Join("　",new[]{c.Field,c.Rank is int r?$"Rank.{r}":"",c.Meseta is decimal m?$"獲得N-メセタ +{m:0}%":"",c.Rare is decimal d?$"レアドロップ倍率 +{d:0}%":""}.Where(x=>x.Length>0));
    SessionConditions? Dialog(SessionConditions c,bool start,Guid? id=null,StartAudit? audit=null){
        var dlg=new ConditionsDialog(this,prefs,c,records.FirstOrDefault(x=>x.Id!=id&&x.Status!="active")?.Conditions,start);
        long? shown=null;
        dlg.ContentRendered+=(_,_)=>shown??=audit?.Mark("conditions.shown");
        if(dlg.ShowDialog()!=true){audit?.Mark("conditions.cancel",since:shown);return null;}
        audit?.Mark("conditions.ok",since:shown);Save(audit);return dlg.Result;
    }
    void EditConditions(bool saved){
        if(!saved&&(starting||view?.Draining==true||view?.Saving.Contains("再試行")==true))return;
        var s=saved?Selected:view?.Active==true?view.Session:null;if(saved&&s==null)return;
        var c=Dialog(s?.Conditions??draft,false,s?.Id);if(c==null)return;
        if(s!=null)ctl.EditIncome(s.Id,x=>x with{Conditions=c});else {
            draft=c;hiddenResult=view?.Session?.Id;
            if(view is {} last){view=null;Update(last);}else measureConditions.Update(c);
        }
    }
    Guid? hiddenResult;
    void RevealSelected(){
        if(!bulk&&sessions.SelectedItem is {} item&&tabs.SelectedIndex==1)
            Dispatcher.InvokeAsync(()=>{if(!bulk&&sessions.SelectedItem==item)sessions.ScrollIntoView(item);},System.Windows.Threading.DispatcherPriority.Loaded);
    }
    void SelectSaved(Checkpoint saved){
        if(bulk)ToggleBulk();
        if(!sessions.Items.Cast<HistoryEntry>().Any(x=>x.Raw.Id==saved.Id))historyRange.SelectedIndex=0;
        var row=sessions.Items.Cast<HistoryEntry>().FirstOrDefault(x=>x.Raw.Id==saved.Id);
        if(row!=null){sessions.SelectedItem=row;RevealSelected();}
    }
    string SaveLabel(MeterView? v){
        if(v==null)return "未計測";
        if(v.Saving.StartsWith("保存失敗")||v.Saving.StartsWith("途中保存失敗"))return "保存失敗";
        if(v.Saving.StartsWith("保存待ち"))return "保存待ち";
        return v.Active?"途中保存済":v.Session!=null&&v.Session.Id!=hiddenResult?"保存済み":"未計測";
    }
    internal StartAudit? attempt,exitAttempt;
    void StopMeasurement(bool exit){
        displayLights.Stop(view);
        ctl.Stop(exit);
        measure.IsEnabled=false;
        RefreshOverlay();
    }
    void Measure(){
        if(starting||closing||deferClose)return;
        if(view?.Active==true){StopMeasurement(false);return;}
        ctl.Prefetch.Cancel("measure");
        var a=attempt=new StartAudit(prefs.Prompt);
        SessionConditions? c;
        try{c=prefs.Prompt?Dialog(draft,true,audit:a):draft;}
        catch(Exception ex){a.Mark("conditions.failed",ex.GetType().Name);throw;}
        if(c==null){a.Mark("start.cancel");return;}
        starting=true;measure.IsEnabled=false;
        ctl.Start(1000,c,()=>Dispatcher.InvokeAsync(()=>{
            starting=false;
            if(deferClose)Close();
            else if(view!=null)measure.IsEnabled=view.Active||view.GameConnected;
        }),a,prefs.BoostNotifications,prefs.NotifyMeseta,prefs.NotifyRare);
    }
    StartAudit? waitingForIncome;
    void Update(MeterView v){
        bool suppress=MeasurementDisplay.SuppressPse(v,SessionClock.Counter(TimeProvider.System));
        bool canMeasure=!starting&&!v.Draining&&!closing&&!v.Saving.StartsWith("保存待ち")&&(v.Active||v.GameConnected)
            &&(!v.Active||!displayLights.Stopped(v)||v.Saving.Contains("再試行"));
        if(view==v && suppressPse==suppress && measure.IsEnabled==canMeasure)return;
        if(v.First!=null)waitingForIncome=v.First;
        if(waitingForIncome is {} pending && v.Session is {} measured && measured.Total.Farming>0){
            pending.Mark("ui.first_income");waitingForIncome=null;
        }
        if(!v.Active)waitingForIncome=null;
        LogState(v);
        if(v.Active)hiddenResult=null;
        if(view?.Active==true&&!v.Active&&v.Session is {Status:"complete"} saved){draft=new();SelectSaved(saved);}
        view=v;editor?.Observe(v.Session);RefreshOverlay(suppress);
        var s=hiddenResult!=null&&hiddenResult==v.Session?.Id?null:v.Session;liveCorrection.IsEnabled=v.Active&&!v.Draining&&!v.Saving.Contains("再試行");measure.Content=v.Saving.Contains("再試行")?"保存を再試行":v.Active?"終了して保存":"計測開始";measure.IsEnabled=canMeasure;
        sessionStatus.Text=v.Active?"● 計測中":"待機中";burstCount.Text=$"全{s?.Bursts.Length??0}件";

        var values=Metrics.Format(s);for(int i=0;i<values.Length;i++)metricValues[i].Text=values[i];
        var lights=displayLights.Tab(v,s);
        var condition=s?.Conditions??draft;measureConditions.Update(condition,lights.Meseta,lights.Rare);
        if(s==null){liveIncome.Update(null);visibleBursts.Clear();chart.Update(null);utilization.Update(null);return;}
        liveIncome.Update(s);
        if(tabs.SelectedIndex==0){
            utilization.Update(s);
            var labels=s.Bursts.OrderByDescending(b=>b.Id==s.Current).ThenByDescending(b=>b.Start).Select(b=>BurstEntry.From(s,b)).ToArray();
            while(visibleBursts.Count>labels.Length)visibleBursts.RemoveAt(visibleBursts.Count-1);
            for(int i=0;i<labels.Length;i++){
                if(i>=visibleBursts.Count)visibleBursts.Add(labels[i]);
                else if(visibleBursts[i]!=labels[i])visibleBursts[i]=labels[i];
            }
        }
        if(WindowState!=WindowState.Minimized&&tabs.SelectedIndex==0){chart.Update(s);}
    }
    bool loadingRecords, firstHistory=true;
    void Load(List<Checkpoint> all){
        var watch=System.Diagnostics.Stopwatch.StartNew();
        loadingRecords=true;
        records=all.Where(s=>s.Status!="active").ToList();
        UpdateFilterChoices();
        loadingRecords=false;FilterHistory();ShowStats();
        if(firstHistory){firstHistory=false;SupportLog.Add($"起動　履歴と統計の画面反映 {watch.ElapsedMilliseconds} ms　{records.Count}件");}
    }
    void ShowHistory(){
        if(bulk||refreshingSessions)return;historyDuty.Update(Selected);SizeHistory();
        if(Selected is not {} raw){historyText.Text="保存履歴なし";historyCondition.Update(new());foreach(var tile in historyMetrics)tile.Text="—";savedCount.Text="0件";historyChart.Update(null);savedBursts.ItemsSource=null;savedIncome.Update(null);return;}var s=IncomeCorrections.Project(raw);
        excludeStats.IsChecked=s.ExcludeStatistics;historyChart.Update(s);historyText.Text=$"{Metrics.Date(s.Start)}　{Metrics.Status(s.Status)}"+(ProductVersion.Supported(s.Specification)?"":"・旧形式");historyText.ToolTip=ProductVersion.Supported(s.Specification)?null:"旧集計形式・統計対象外";historyCondition.Update(s.Conditions,s.MesetaWarned,s.RareWarned);
        var values=Metrics.Format(s);for(int i=0;i<4;i++)historyMetrics[i].Text=values[i];savedCount.Text=$"{s.Bursts.Length}件　完全 {s.Bursts.Count(b=>IncomeCorrections.Eligible(s,b,3))}件";
        savedIncome.Update(s);
        savedBursts.ItemsSource=s.Bursts.OrderByDescending(b=>b.Start).Select(b=>BurstEntry.From(s,b)).ToArray();
    }
    const string OfficialSite="https://meseta-burst-nemu.bluishgate.chatgpt.site/";
    static CheckBox Switch(string name,bool on,Action<bool> commit){
        var box=new CheckBox{Content=name,IsChecked=on,FontSize=13,VerticalAlignment=VerticalAlignment.Center};
        box.Click+=(_,_)=>commit(box.IsChecked==true);return box;
    }
    void BuildBoostSettings(Panel general){
        const string explanation="入力したブースト倍率と実際の効果にずれがありそうなとき、ログから推測してお知らせします。計測開始時からのずれも対象です。取得が少ないときなどは判定できません。統計には入力した条件が使われます。";
        var children=new StackPanel{Orientation=Orientation.Horizontal,HorizontalAlignment=HorizontalAlignment.Left};
        void EnableChildren(bool enabled){
            children.IsEnabled=enabled;
            children.Opacity=enabled?1:.6;
        }
        var master=Switch("ブースト効果の変化を知らせる",prefs.BoostNotifications,x=>{
            prefs.BoostNotifications=x;EnableChildren(x);Save();
        });
        var meseta=Switch("獲得N-メセタ",prefs.NotifyMeseta,x=>{prefs.NotifyMeseta=x;Save();});
        var rare=Switch("レアドロップ倍率",prefs.NotifyRare,x=>{prefs.NotifyRare=x;Save();});
        master.ToolTip=meseta.ToolTip=rare.ToolTip=explanation;
        foreach(var child in new[]{meseta,rare}){
            child.FontSize=12;
            child.SetResourceReference(FrameworkElement.StyleProperty,"BoostChildSwitch");
            children.Children.Add(child);
        }
        EnableChildren(prefs.BoostNotifications);
        general.Children.Add(master);
        // Measure the two switches as one item. WrapPanel gives each item the
        // full available width, so a narrow remainder moves the whole note.
        var options=new WrapPanel{Orientation=Orientation.Horizontal};
        options.Children.Add(new Border{Margin=new Thickness(14,5,0,0),Padding=new Thickness(10,0,0,0),
            BorderBrush=Brush("#43505C"),BorderThickness=new Thickness(1,0,0,0),Child=children});
        var note=Hint("計測中の変更は次回の計測開始から反映されます。");
        note.Name="BoostApplyNote";
        note.TextTrimming=TextTrimming.None;
        note.TextWrapping=TextWrapping.Wrap;
        note.IsHitTestVisible=false;
        // Share the existing 5 DIP top inset on one line. Only a second
        // line adds another 5 DIP above the note.
        note.Margin=new Thickness(4,5,0,0);
        options.Children.Add(note);
        general.Children.Add(options);
    }
    void BuildSettings(Panel p){
        static StackPanel SettingCard(Panel host,string title){
            var panel=Card(host,title);var frame=(Border)panel.Parent;frame.Padding=new Thickness(16,12,16,12);frame.Margin=new Thickness(0,0,0,10);return panel;
        }
        static void Divider(Panel card)=>card.Children.Add(new Border{Height=1,Background=Brush("#37414B"),Margin=new Thickness(0,8,0,8)});
        var general=SettingCard(p,"一般");
        general.Children.Add(Switch("計測開始時に計測条件の入力画面を開く",prefs.Prompt,x=>{prefs.Prompt=x;Save();}));
        Divider(general);BuildBoostSettings(general);
        var ov=SettingCard(p,"オーバーレイ");
        var enabled=Switch("",prefs.Enabled,x=>{prefs.Enabled=x;Save();});enabled.ToolTip="オーバーレイ全体を表示";HeaderAction(ov,enabled);
        var scaleText=Text(13);scaleText.Name="ScaleValue";scaleText.Width=48;scaleText.Margin=new Thickness(16,4,16,4);scaleText.TextAlignment=TextAlignment.Right;scaleText.Text=$"{prefs.Scale:P0}";
        var scale=new Slider{Minimum=.65,Maximum=2,TickFrequency=.05,IsSnapToTickEnabled=true,Value=prefs.Scale,Name="OverlayScale",MaxWidth=300,HorizontalAlignment=HorizontalAlignment.Stretch,VerticalAlignment=VerticalAlignment.Center};
        var sizing=new DockPanel{Margin=new Thickness(0,0,45,0),MaxWidth=458,HorizontalAlignment=HorizontalAlignment.Left};
        var sizeLabel=new TextBlock{Name="ScaleLabel",Text="表示サイズ",FontSize=13,VerticalAlignment=VerticalAlignment.Center};
        sizing.Children.Add(sizeLabel);sizing.Children.Add(scaleText);var trackSlot=new Border{Child=scale};
        sizing.Children.Add(trackSlot);
        trackSlot.SizeChanged+=(_,_)=>scale.Width=Math.Max(0,Math.Min(300,trackSlot.ActualWidth));
        scale.HorizontalAlignment=HorizontalAlignment.Left;
        sizing.Width=458;
        ov.SizeChanged+=(_,_)=>sizing.Width=Math.Max(0,Math.Min(458,ov.ActualWidth-45));
        ov.Children.Add(sizing);
        scale.ValueChanged+=(_,_)=>{prefs.Scale=scale.Value;scaleText.Text=$"{prefs.Scale:P0}";Save();};
        Divider(ov);
        var colors=new Grid{MaxWidth=482,HorizontalAlignment=HorizontalAlignment.Left};
        for(int i=0;i<5;i++)colors.ColumnDefinitions.Add(new(){Width=i%2==0?new GridLength(1,GridUnitType.Star):new GridLength(16)});
        colors.Width=482;
        ov.SizeChanged+=(_,_)=>colors.Width=Math.Max(0,Math.Min(482,ov.ActualWidth));
        var swatches=new List<Button>();
        void Paint(){for(int i=0;i<swatches.Count;i++)swatches[i].BorderBrush=Brush(prefs.Colors[i]);}
        SettingRow(ov,"外周色",ActionButton("既定色に戻す",()=>{prefs.Colors=new Preferences().Colors;Paint();Save();}));
        colors.Margin=new Thickness(0,6,0,0);ov.Children.Add(colors);
        foreach(var label in new[]{"待機中","非バースト中","バースト中"}){int i=swatches.Count;var b=ActionButton(label,()=>{var hex=PickColor(prefs.Colors[i]);if(hex!=null){prefs.Colors[i]=hex;Paint();Save();}});b.BorderThickness=new Thickness(3);b.Height=30;b.Padding=new Thickness(4,1,4,1);b.HorizontalAlignment=HorizontalAlignment.Stretch;b.Margin=new Thickness(0,2,0,2);b.Name="BorderColor"+i;Grid.SetColumn(b,i*2);swatches.Add(b);colors.Children.Add(b);}Paint();
        Divider(ov);var resetActions=new StackPanel{Orientation=Orientation.Horizontal};
        resetActions.Children.Add(ActionButton("位置を初期化",()=>{overlay.Left=prefs.Left=SystemParameters.WorkArea.Right-(overlay.ActualWidth>0?overlay.ActualWidth:334)-16;overlay.Top=prefs.Top=SystemParameters.WorkArea.Top+16;Save();}));
        resetActions.Children.Add(ActionButton("表示項目を既定値に戻す",()=>{prefs.DefaultItems();RefreshEyes();Save();}));
        SettingRow(ov,"配置と表示項目",resetActions,"個別表示と件数は計測タブで変更");
        var data=SettingCard(p,"データ管理");
        SettingRow(data,"保存先",ActionButton("フォルダーを開く",()=>System.Diagnostics.Process.Start(new System.Diagnostics.ProcessStartInfo(Controller.Folder){UseShellExecute=true})),ScreenshotFolder==null?Controller.Folder:@".\data");
        Divider(data);DataControls(data);
        var support=SettingCard(p,"サポート");var version=Hint($"MesetaBurst {typeof(MeterWindow).Assembly.GetName().Version?.ToString(4)}　Copyright © 2026 ねむりねこ");HeaderAction(support,version);
        SettingRow(support,"診断情報",ActionButton("診断情報を出力",ExportSupport),"計測開始・終了、接続・認識状態とエラー　直近7日　自動送信なし");
        var website=ActionButton("MesetaBurst 公式サイト",()=>{
            try {
                using var opened=System.Diagnostics.Process.Start(
                    new System.Diagnostics.ProcessStartInfo(OfficialSite){UseShellExecute=true});
            } catch(Exception ex) when (ex is System.ComponentModel.Win32Exception
                or InvalidOperationException or NotSupportedException
                or System.IO.IOException or UnauthorizedAccessException
                or System.Security.SecurityException) {
                Dialogs.Show(this,"公式サイトを開けませんでした。既定のブラウザーの設定を確認してください。");
            }
        });
        website.Background=Brushes.Transparent;website.BorderThickness=new Thickness(0);website.Padding=new Thickness(0,6,0,0);website.Foreground=Brush("#B7CDE1");support.Children.Add(website);
        var danger=SettingCard(p,"初期化・削除");
        var lastFrame=(Border)danger.Parent;
        lastFrame.Name="SettingsLastCard";
        lastFrame.Margin=new Thickness(0);
        SettingRow(danger,"設定を既定値へ戻す",ActionButton("全設定を初期化",ResetPreferences),"保存履歴と追加エリア・ランクは保持されます");
        Divider(danger);var delete=ActionButton("全履歴削除",()=>Delete(true));delete.SetResourceReference(StyleProperty,"DangerButton");
        SettingRow(danger,"保存セッションをすべて削除",delete,"設定は保持されます。削除前に履歴をバックアップします。",true);
    }
    static TextBlock Hint(string message){
        return new TextBlock{Text=message,ToolTip=message,FontSize=11,Foreground=Brush("#8294A8"),TextTrimming=TextTrimming.CharacterEllipsis,VerticalAlignment=VerticalAlignment.Center};
    }
    static void SettingRow(Panel parent,string label,FrameworkElement control,string? info=null,bool warning=false){
        var row=new DockPanel();parent.Children.Add(row);control.VerticalAlignment=VerticalAlignment.Center;DockPanel.SetDock(control,Dock.Right);row.Children.Add(control);
        var left=new StackPanel{VerticalAlignment=VerticalAlignment.Center,Margin=new Thickness(0,0,12,0)};row.Children.Add(left);
        left.Children.Add(new TextBlock{Text=label,FontSize=13});
        if(info!=null){var hint=Hint(info);hint.Margin=new Thickness(0,5,0,0);if(warning){hint.FontSize=12;hint.Foreground=ProductUi.LabelBrush;}left.Children.Add(hint);}
    }
    string? PickColor(string hex)=>Dialogs.Color(this,hex);

}
internal static class Program
{
    internal static readonly System.Diagnostics.Stopwatch Startup=new();
    [STAThread]public static void Main(string[] args){Startup.Start();
        if(args is ["--website-screenshots",..]){
            MessageBox.Show("サイト用画面採取には撮影専用の内部版が必要です。","MesetaBurst");
            Environment.ExitCode=2;
            return;
        }
        using var instance=SingleInstance.Enter();if(instance==null)return;try{
        if(args is ["--screenshots",var folder]){
            var allowed=Path.Combine(PortablePaths.Data,"screenshots");
            if(!Path.GetFullPath(folder).Equals(Path.GetFullPath(allowed),StringComparison.OrdinalIgnoreCase))
                throw new IOException("画面採取は data\\screenshots 内のみ利用できます。");
            var target=Path.Combine(allowed,DateTime.Now.ToString("yyyyMMdd_HHmmss_fff")+"_"+Guid.NewGuid().ToString("N"));
            MeterWindow.SampleFolder=MeterWindow.ScreenshotFolder=Meseta.Storage.ManagedFiles.EnsureDirectory(target);
            SupportLog.Disabled=true;
        }else Meseta.Storage.ManagedFiles.Probe(Controller.Folder);
    }catch(Exception e){Dialogs.Show(SafeLaunch.WriteFailure(e,Controller.Folder,"保存先の書込み確認")??
        ("保存先に書き込めません。書き込み可能なフォルダーで起動してください。\n"+Controller.Folder+"\n"+e.Message));return;}
    var app=new Application{ShutdownMode=ShutdownMode.OnExplicitShutdown};HoverTips.Install(app);
    var initial=MeterWindow.SampleFolder==null?SafeLaunch.Prepare():new Preferences();if(initial==null){app.Shutdown();return;}
    var main=new MeterWindow(initial);app.MainWindow=main;app.ShutdownMode=ShutdownMode.OnMainWindowClose;long built=Startup.ElapsedMilliseconds;
    void FirstRender(object? sender,EventArgs args){
        main.ContentRendered-=FirstRender;
        main.AfterRender(built);
    }
    main.ContentRendered+=FirstRender;
    app.Run(main);StartAudit.Exit(main.exitAttempt??main.attempt,"app.normal");if(main.RestartRequested){instance.Dispose();System.Diagnostics.Process.Start(Environment.ProcessPath!);}}
}

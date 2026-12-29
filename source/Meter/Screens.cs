using Meseta.Storage;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Meseta.Measurement;
namespace MesetaOverlayProbe;

internal sealed partial class MeterWindow
{
    internal static string? ScreenshotFolder;
    internal static string? SampleFolder;
    internal async Task CaptureScreens(){
        var destination=ScreenshotFolder!;
        var progress=new List<string>();
        void Log(string message)=>progress.Add(DiagnosticPaths.Clean(message));
        void WriteLines(string name,IEnumerable<string> lines)=>ManagedFiles.WriteNew(Path.Combine(destination,name),System.Text.Encoding.UTF8.GetBytes(string.Join(Environment.NewLine,lines)+Environment.NewLine));
        Log("START");
        const long second=1_000_000_000, origin=1796346000L*second;
        var session=new LiveSession(origin,1000,true,new(),true){CollectFrameDetails=false};
        session.Ledger.Add(new(origin+second,origin+2*second,IncomeSource.Explicit),new(Direct:1500),"[Pickup]");
        var raw=session.Snapshot(origin+3540*second,"complete",corrected:true);
        var bursts=Enumerable.Range(1,18).Select(i=>{
            long start=origin+(90+(i-1)*190L)*second;int amount=80000+i%4*12000;
            return new BurstRecord(i,start,start+110*second,i%4==0?"observed_refill":"observed_yellow_transition","visual_depleted",110,
                new(i%5==0?"yes":"no",i%4==0?"yes":"no",true,false),new(Direct:amount),110*second,NominalClass:110){EstimatedKills=100+i*3};
        }).ToArray();
        long total=bursts.Sum(b=>b.Amount.Farming);var buckets=new long[raw.MinuteIncome.Length];buckets[0]=1500;
        foreach(var b in bursts)buckets[(b.End!.Value-raw.Start)/ProductMetrics.Minute]+=b.Amount.Farming;
        raw=raw with {Bursts=bursts,VisualEnds=bursts.ToDictionary(b=>b.Id,b=>b.Start+106590000000),Burst=new(Direct:total),
            Total=new(Direct:total+1500),Normal=new(Direct:1500),MinuteIncome=buckets,BurstNs=1980*second,
            NormalNs=raw.Elapsed-1980*second,RecentBurstNs=1980*second,RecentNormalNs=raw.Elapsed-1980*second,
            Conditions=new("デクストベース",2,40,130,"画面確認用","ソロ とても長いタグの全文を確認する テスト 周回 長時間")};
        var geometry=new List<string>{"screen\tcontrol\twidth_DIP\theight_DIP\tviewport_height_DIP\textent_height_DIP\trole\tx_DIP\ty_DIP\tviewport_width\textent_width\tvertical_unit\titems\tvisible_rows\tstart_ns\tend_ns"};
        var sample=new MeterView(IncomeCorrections.Project(raw),"NGS接続","途中保存済み","監視中",true,false,true,true,false,false);
        try{
            var records=Enumerable.Range(0,12).Select(i=>{
                if(i==0)return raw;
                long diff=i*86400L*second;
                return raw with{
                    Id=Guid.NewGuid(),Start=raw.Start-diff,End=raw.End-diff,
                    Conditions=raw.Conditions with {Field=i==1?"追加エリア名の全文と省略表示を確認するための長いテスト名":i==6?"異界戦線：凍土エリア峡江部":i==7?"ヴァンフォード研究所跡":$"エリア{i}",Meseta=i==2?0:i==3?null:40,Rare=i==4?null:i==5?0:130},
                    Bursts=bursts.Select(b=>b with{Start=b.Start-diff,End=b.End-diff}).ToArray(),
                    VisualEnds=raw.VisualEnds!.ToDictionary(v=>v.Key,v=>v.Value-diff),
                    Receipts=raw.Receipts?.Select(v=>v with{Window=v.Window with{From=v.Window.From-diff,Until=v.Window.Until-diff}}).ToArray()
                };
            }).ToList();
            Load(records);Update(sample);
            async Task Snapshot(FrameworkElement window,string name){
                Log("BEGIN "+name);
                await window.Dispatcher.InvokeAsync(()=>window.UpdateLayout(),DispatcherPriority.ApplicationIdle);
                var dpi=VisualTreeHelper.GetDpi(window);
                var bitmap=new RenderTargetBitmap((int)Math.Ceiling(window.ActualWidth*dpi.DpiScaleX),(int)Math.Ceiling(window.ActualHeight*dpi.DpiScaleY),dpi.PixelsPerInchX,dpi.PixelsPerInchY,PixelFormats.Pbgra32);
                static int VisibleRows(DataGrid table){
                    int count=0;
                    foreach(var item in table.Items){
                        if(table.ItemContainerGenerator.ContainerFromItem(item) is not DataGridRow row || !row.IsVisible)continue;
                        var p=row.TranslatePoint(new Point(),table);
                        if(p.Y>=(double.IsNaN(table.ColumnHeaderHeight)?20:table.ColumnHeaderHeight)-1 && p.Y+row.ActualHeight<=table.ActualHeight+1)count++;
                    }
                    return count;
                }
                void Inspect(DependencyObject root,string parent){
                    string role=parent;
                    if(root is FrameworkElement el && el.IsVisible){
                        bool card=el is Border && el.Parent is SessionPage;
                        if(card)role="card"+((Panel)el.Parent).Children.IndexOf(el);
                        if(el==sessions)role="sessions";
                        if(el==burstList)role="liveBursts";
                        if(el==savedBursts)role="savedBursts";
                        if(el==historyChart)role="historyTrend";
                        if(el==chart)role="liveTrend";
                        if(el==historyDuty)role="historyDuty";
                        if(el==excludeStats)role="statisticsExclusion";
                        if(el==navigation)role="navigation";
                        if(el==rangeText)role="range";
                        if(el==earlier)role="earlier";
                        if(el==later)role="later";
                        if(el==bulkToggle)role="bulkToggle";
                        if(el==export)role="export";
                        if(el==remove)role="remove";
                        if(el==more)role="plus";
                        if(el==fewer)role="minus";
                        foreach(var eye in eyes)if(el==eye.Value)role="eye"+eye.Key;
                        if(el==chipsLine)role="filters";
                        if(el is DataGridCell cell && cell.DataContext is BurstEntry entry)
                            role=(parent.StartsWith("saved")?"saved":"live")+".cell"+cell.Column?.DisplayIndex+(entry.Fixed5?".fixed5":"");
                        if(el is Slider or Button && el.Name!="")role=el.Name;
                        if(el is Slider && el.Name=="")role="rgb";
                        if(el is TextBlock {Name:"AreaName"} areaText){
                            var glyphs=new FormattedText(areaText.Text,System.Globalization.CultureInfo.CurrentCulture,FlowDirection.LeftToRight,
                                new Typeface(areaText.FontFamily,areaText.FontStyle,areaText.FontWeight,areaText.FontStretch),
                                areaText.FontSize,areaText.Foreground,dpi.PixelsPerDip);
                            role=Preferences.BuiltInAreas.Contains(areaText.Text)?"registeredArea":"customArea";
                            if(role=="registeredArea"&&glyphs.Width>el.ActualWidth+.5)
                                Log($"FAIL {name} registered label {areaText.Text} requires {glyphs.Width:F1}, actual {el.ActualWidth:F1}");
                        }
                        if(el is SessionViewport)role="outer";
                        bool overlayPart=el.Name.StartsWith("Overlay",StringComparison.Ordinal);
                        if(overlayPart)role=el.Name;
                        bool settingsPart=el.Name is "BoostApplyNote" or "SettingsLastCard";
                        if(overlayPart || settingsPart || el==chipsLine || el is Window or DataGridCell or ScrollViewer or DataGrid or DataGridColumnHeader or TrendChart or Slider or Thumb or Button or CheckBox ||
                            el==navigation || el==rangeText || card || el.Name=="ScaleValue" || el.Name=="ScaleLabel" || el.Name=="AreaName"){
                            var sc=el as ScrollViewer;
                            var table=el as DataGrid;
                            var xy=el.TranslatePoint(new Point(),window);
                            string unit=sc?.CanContentScroll==true?"logical":"DIP";
                            if(el is DataGridColumnHeader h)role+=".col"+h.Column?.DisplayIndex;
                            if(el.Name is "ScaleValue" or "ScaleLabel")role=el.Name;
                            int? visible=table==null?null:VisibleRows(table);
                            long? from=el==historyChart?range.Start:null,until=el==historyChart?range.End:null;
                            geometry.Add(FormattableString.Invariant($"{name}\t{el.GetType().Name}\t{el.ActualWidth:F1}\t{el.ActualHeight:F1}\t{sc?.ViewportHeight:F1}\t{sc?.ExtentHeight:F1}\t{(settingsPart?el.Name:role)}\t{xy.X:F1}\t{xy.Y:F1}\t{sc?.ViewportWidth:F1}\t{sc?.ExtentWidth:F1}\t{unit}\t{table?.Items.Count}\t{visible}\t{from}\t{until}"));
                        }
                    }
                    for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)Inspect(VisualTreeHelper.GetChild(root,i),role);
                }
                Inspect(window,"window");
                bitmap.Render(window);var encoder=new PngBitmapEncoder();encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var stream=new MemoryStream();encoder.Save(stream);ManagedFiles.WriteNew(Path.Combine(destination,name+".png"),stream.ToArray());
                Log("OK "+name);
            }
            foreach(var (index,name) in new[]{(0,"01_measurement"),(1,"04_history"),(2,"05_statistics"),(3,"06_comparison"),(4,"07_settings")}){
                tabs.SelectedIndex=index;await Snapshot(this,name);
            }
            // Build coherent, isolated sessions with activity throughout the viewport.
            Checkpoint Scenario(int lengthSeconds,int number,long extra=0){
                long elapsed=lengthSeconds*second;
                var minutes=new long[(lengthSeconds+59)/60];minutes[0]=1500+extra;
                var sampleBursts=Enumerable.Range(0,number).Select(i=>{
                    var b=bursts[i%bursts.Length];
                    long start=origin+second*(60+(long)i*(lengthSeconds-175)/Math.Max(number-1,1));
                    long end=start+110*second;
                    minutes[(end-origin)/ProductMetrics.Minute]+=b.Amount.Farming;
                    return b with{Id=i+1,Start=start,End=end};
                }).ToArray();
                long known=sampleBursts.Sum(b=>b.KnownNs);
                long recent=sampleBursts.Sum(b=>Math.Max(0,b.End!.Value-Math.Max(b.Start,origin+elapsed-3600*second)));
                long sum=sampleBursts.Sum(b=>b.Amount.Farming);
                return raw with{
                    Id=Guid.NewGuid(),End=origin+elapsed,Bursts=sampleBursts,
                    VisualEnds=sampleBursts.ToDictionary(b=>b.Id,b=>b.Start+106590000000),
                    Total=new(Direct:sum+1500+extra),Normal=new(Direct:1500+extra),Burst=new(Direct:sum),
                    BurstNs=known,NormalNs=elapsed-known,RecentBurstNs=recent,RecentNormalNs=Math.Min(elapsed,3600*second)-recent,
                    MinuteIncome=minutes,SmallResidualMinutes=new long[minutes.Length]};
            }
            var (editor,_)=Dialogs.ColorEditor(this,prefs.Colors[1]);
            editor.Show();await Snapshot(editor,"20_rgb");editor.Close();
            tabs.SelectedIndex=0;
            foreach(int number in new[]{0,2}){
                Update(sample with{Session=IncomeCorrections.Project(Scenario(3540,number))});
                await Snapshot(this,$"21_measurement_{number}");
            }
            Update(sample);
            tabs.SelectedIndex=1;
            Load([raw with{ExcludeStatistics=true}]);await Snapshot(this,"22_history_excluded");
            Load([Scenario(10800,36)]);await Snapshot(this,"23_history_180");
            if(range.Visible)Log("FAIL 180 minutes navigation");
            var longRun=Scenario(15328,48);
            Load([longRun]);await Snapshot(this,"16_history_255_start");
            MoveRange(true);await Snapshot(this,"24_history_255_60");
            MoveRange(true);await Snapshot(this,"17_history_255_end");
            if(range.End!=longRun.Elapsed||range.Right)Log("FAIL graph end");
            Load([longRun with{Conditions=longRun.Conditions with{Rare=0}}]);
            ToggleBulk();await Snapshot(this,"25_bulk_single");ToggleBulk();
            if(range.End!=longRun.Elapsed)Log("FAIL same session position");
            Load([]);ToggleBulk();await Snapshot(this,"26_bulk_no_rows");ToggleBulk();
            var large=Scenario(3540,18,1_250_000_000);
            Load([large,records[1],records[6],records[7]]);tabs.SelectedIndex=2;await Snapshot(this,"15_statistics_long_amount");
            Load(records);tabs.SelectedIndex=1;SelectSaved(raw);sessions.Focus();await Snapshot(this,"08_history_focus");historyOrder.Focus();await Snapshot(this,"09_history_inactive");ToggleBulk();await Snapshot(this,"10_bulk_empty");SetBulk(true);await Snapshot(this,"11_bulk_selected");
            if(Chosen().Length!=records.Count || export?.IsEnabled!=true)Log("FAIL 一括選択の検証失敗");
            SetBulk(false);if(export?.IsEnabled!=false||remove?.IsEnabled!=false)Log("FAIL 空選択時の操作状態");
            ToggleBulk();if(Selected?.Id!=raw.Id)Log("FAIL 閲覧対象の復帰に失敗");
            tabs.SelectedIndex=0;
            Update(sample with{Saving="保存失敗"});await Snapshot(this,"18_measurement_save_error");
            Update(sample with{Active=false,Saving="保存済み"});await Snapshot(this,"19_measurement_complete");
            Update(sample);Log("BEGIN dialogs");
            var correctionSample=raw with{
                Normal=raw.Normal with{Residual=2584,Other=456},Total=raw.Total with{Residual=2584,Other=456},
                Receipts=[..raw.Receipts!,new(2,new(origin+second,origin+2*second,IncomeSource.Residual),1000,Route.Reward,null),
                    new(3,new(origin+second,origin+2*second,IncomeSource.Residual),1500,Route.Unclassified,null),
                    new(4,new(origin+second,origin+2*second,IncomeSource.Explicit),456,Route.NpcSale,null)]
            };
            foreach(var (dialog,name) in new (Window,string)[]{(new ConditionsDialog(this,prefs,raw.Conditions,null,false),"02_conditions"),(new IncomeWindowEditor(correctionSample,ctl){Owner=this},"03_income")}){
                dialog.Show();await Snapshot(dialog,name);
                if(dialog is ConditionsDialog tags && tags.MoreTags is {} more){
                    more.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Button.ClickEvent));
                    await dialog.Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ApplicationIdle);
                    if(tags.ExpandedTags is {} popup)await Snapshot(popup,"12_tags_expanded");
                }
                dialog.Close();
            }
            var recallable=new ConditionsDialog(this,prefs,new(),raw.Conditions,false);
            recallable.Show();await Snapshot(recallable,"43_conditions_recallable");recallable.Close();
            var toggled=correctionSample with{IncomeSwitches=new(){[IncomeGroup.Trial]=false}};
            var alternate=new IncomeWindowEditor(toggled,ctl){Owner=this};alternate.Show();await Snapshot(alternate,"13_income_excluded");alternate.Close();
            Update(sample with{ScreenWarning=true,LogWarning=true});tabs.SelectedIndex=0;await Snapshot(this,"14_measurement_warnings");Update(sample);
            overlay.Show();overlay.ShowState(sample,prefs);await Snapshot(overlay,"07_overlay");
            var active=raw with{
                Current=bursts[^1].Id,Status="active",
                Bursts=bursts.Select(b=>b.Id==bursts[^1].Id?
                    b with{End=null,EndReason=null,KnownNs=80_060_000_000,EstimatedKills=1385}:b).ToArray()
            };
            async Task Warnings(Preferences layout,string prefix){
                overlay.Configure(layout);
                var anchor=new Dictionary<string,(Point Position,Size Size)>();
                // The dock, history, metric values, and grip cannot move with the warning mask.
                foreach(int mask in Enumerable.Range(0,16)){
                    overlay.ShowState(sample with{
                        Session=active with{MesetaWarning=(mask&4)!=0,RareWarning=(mask&8)!=0},
                        ScreenWarning=(mask&1)!=0,LogWarning=(mask&2)!=0},layout);
                    await Snapshot(overlay,$"{prefix}_{mask}");
                    var notices=new List<FrameworkElement>();
                    int field=0,shown=0;
                    void CheckLayout(DependencyObject root){
                        if(root is FrameworkElement e&&e.IsVisible){
                            int bit=e.Name switch{"OverlayPse"=>1,"OverlayLog"=>2,"OverlayMeseta"=>4,"OverlayRare"=>8,_=>0};
                            if(bit!=0){notices.Add(e);shown|=bit;}
                            else if(e==overlay || e.Name.StartsWith("Overlay",StringComparison.Ordinal) || e is TextBlock){
                                string key=e==overlay?"window":e is TextBlock?"T"+field++:e.Name;
                                var current=(e.TranslatePoint(new Point(),overlay),e.RenderSize);
                                if(mask==0)anchor[key]=current;
                                else if(!anchor.TryGetValue(key,out var point)||!point.Equals(current))Log($"FAIL {prefix} {mask} shifted {key}");
                            }
                        }
                        for(int i=0;i<VisualTreeHelper.GetChildrenCount(root);i++)CheckLayout(VisualTreeHelper.GetChild(root,i));
                    }
                    CheckLayout(overlay);
                    if(shown!=mask)Log($"FAIL {prefix} {mask} warning state");
                    var grip=anchor["OverlayGrip"];
                    double right=grip.Position.X-14*layout.Scale;
                    foreach(var icon in notices){
                        double x=icon.TranslatePoint(new Point(),overlay).X;
                        if(Math.Abs(x+icon.ActualWidth*layout.Scale-right)>1)Log($"FAIL {prefix} {mask} gap {icon.Name}");
                        right=x-5*layout.Scale;
                    }
                }
            }
            foreach(var small in new[]{false,true})
                await Warnings(new Preferences{Scale=small?.7:1},$"overlay_{small}");
            var compact=new Preferences{Visible=new bool[7],HistoryVisible=true,Rows=2};
            await Warnings(compact,"overlay_history");
            if(compact.Toggle(7))Log("FAIL overlay last item disabled");
            compact.Scale=.7;
            for(int rows=1;rows<=10;rows++){
                compact.Rows=rows;
                overlay.Configure(compact);
                overlay.ShowState(sample with{Session=active with{MesetaWarning=true,RareWarning=true},
                    ScreenWarning=true,LogWarning=true},compact);
                await Snapshot(overlay,$"overlay_compact_{rows}");
            }
            overlay.Configure(prefs);
            // Exercise the actual list and chip templates at both requested window widths.
            // Only the isolated --screenshots mode reaches this code.
            var fixedSample=Scenario(3540,3);
            var example=fixedSample.Bursts.Select((b,i)=>b with{
                EstimatedKills=i==0?null:i==1?0:100,
                StartReason=i==0?"partial_or_unknown_start":i==1?"observed_fixed5":"partial_fixed5",
                EndReason=i==0?"visual_depleted;partial_start":"fixed5_end_uncertain;partial_start",
                Nominal=i==0?110:null,NominalClass=i==0?110:null,
                Attributes=new("unknown","unknown",false,false)}).ToArray();
            fixedSample=fixedSample with{Bursts=example};
            static CheckBox FindSwitch(DependencyObject root,string title){
                CheckBox? Find(DependencyObject node){
                    if(node is CheckBox box && Equals(box.Content,title))return box;
                    for(int i=0;i<VisualTreeHelper.GetChildrenCount(node);i++)
                        if(Find(VisualTreeHelper.GetChild(node,i)) is {} found)return found;
                    return null;
                }
                return Find(root)??throw new InvalidOperationException("設定スイッチがありません。");
            }
            static void Toggle(CheckBox box){
                if(!box.IsEnabled)throw new InvalidOperationException("設定スイッチが無効です。");
                box.IsChecked=box.IsChecked!=true;
                box.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            }
            foreach(int width in new[]{744,570}){
                // Screenshot mode has in-memory preferences and Save() returns without writing.
                Width=width;tabs.SelectedIndex=4;
                await Snapshot(this,$"41_notifications_{width}");
                var master=FindSwitch(this,"ブースト効果の変化を知らせる");
                var meseta=FindSwitch(this,"獲得N-メセタ");
                var rare=FindSwitch(this,"レアドロップ倍率");
                if(master.IsChecked!=true||meseta.IsChecked!=true||rare.IsChecked!=true)Log("FAIL boost defaults");
                Toggle(meseta);Toggle(master);
                await Snapshot(this,$"42_notifications_disabled_{width}");
                if(meseta.IsEnabled||rare.IsEnabled||meseta.IsChecked!=false||rare.IsChecked!=true)Log("FAIL boost disabled");
                Toggle(master);Toggle(meseta);
                if(!prefs.BoostNotifications||!prefs.NotifyMeseta||!prefs.NotifyRare)Log("FAIL boost re-enable");
                tabs.SelectedIndex=0;
                Update(sample with{Session=fixedSample with{Current=3,Status="active"}});
                await Snapshot(this,$"27_fixed5_live_{width}");
                tabs.SelectedIndex=1;Load([fixedSample]);SelectSaved(fixedSample);
                await Snapshot(this,$"28_fixed5_history_{width}");
                tabs.SelectedIndex=2;Load(records);
                ResetStatisticsFilters();filterPanel.IsExpanded=true;
                await Snapshot(this,$"44_filter_all_{width}");
                if(Filters().Skip(1).Any(box=>!Equals(box.SelectedItem,anyFilter)||box.ToolTip is not string tip||!tip.EndsWith("全て")))
                    Log("FAIL filter all");
                filterPanel.IsExpanded=false;
                filterRank.SelectedItem="2";filterMeseta.SelectedItem="40";filterRare.SelectedItem="130";
                filterTag.SelectedIndex=1;ShowStats();await Snapshot(this,$"29_filter_extra_{width}");
                filterTag.SelectedIndex=0;filterMeseta.SelectedItem="0";ShowStats();
                await Snapshot(this,$"30_filter_zero_{width}");
                filterTag.SelectedIndex=filterRank.SelectedIndex=filterRare.SelectedIndex=filterMeseta.SelectedIndex=0;
                statsDetail.IsExpanded=true;ShowStats();await Snapshot(this,$"31_detail_{width}");
                tabs.SelectedIndex=3;comparisonMode.SelectedIndex=1;comparisonMetric.SelectedIndex=7;comparisonKind.SelectedIndex=1;
                filterPanel.IsExpanded=true;ShowStats();
                if(comparisonRows.Children.OfType<Expander>().FirstOrDefault() is {} row)row.IsExpanded=true;
                await Snapshot(this,$"32_comparison_{width}");
                filterPanel.IsExpanded=false;
                var comparisonSamples=records.Take(5).Select((source,index)=>source with {
                    Conditions=source.Conditions with{Rank=index+1,Meseta=index*10},
                    Bursts=source.Bursts.Select(b=>b with{EstimatedKills=index switch {
                        0=>null,1=>0,2=>1250,3=>b.Id is 1 or 5?1265:null,_=>1000+b.Id*23
                    }}).ToArray()
                }).ToList();
                Load(comparisonSamples);ResetStatisticsFilters();
                foreach(var group in new[]{0,1})foreach(var attribute in new[]{0,1}){
                    comparisonMode.SelectedIndex=group;
                    comparisonKind.SelectedIndex=attribute;
                    ShowStats();comparisonScroll.ScrollToTop();
                    await Snapshot(this,$"35_ranges_{width}_{group}_{attribute}");
                    var groups=comparisonRows.Children.OfType<Expander>().ToArray();
                    if(groups.Length!=5){Log($"FAIL {width} {group} {attribute} comparison groups");continue;}
                    groups[0].IsExpanded=true;
                    await Snapshot(this,$"36_expanded_{width}_{group}_{attribute}");
                    comparisonScroll.ScrollToBottom();
                    await Snapshot(this,$"37_scrolled_{width}_{group}_{attribute}");
                    if(Math.Abs(comparisonScroll.ScrollableHeight-comparisonScroll.VerticalOffset)>1)
                        Log($"FAIL {width} {group} {attribute} comparison scroll");
                    groups[1].IsExpanded=true;
                    if(groups[0].IsExpanded||groups[1].Content==null)Log("FAIL comparison accordion");
                    groups[1].IsExpanded=false;
                }
                var exampleStats=Scenario(3540,5);
                var known=exampleStats.Bursts.Select(b=>b with{
                    Attributes=b.Attributes with{F=b.Id>3?"yes":"no"},
                    EstimatedKills=b.Id switch{1=>1200,2=>0,_=>null}
                }).ToArray();
                tabs.SelectedIndex=2;
                statsDetail.IsExpanded=false;
                Load([exampleStats with{Bursts=known}]);
                await Snapshot(this,$"38_known_{width}");
                tabs.SelectedIndex=3;
                foreach(int attribute in new[]{0,1}){
                    comparisonKind.SelectedIndex=attribute;
                    string f=attribute==0?"no":"yes";
                    Load([exampleStats with{Bursts=known.Select(b=>b with{Attributes=b.Attributes with{F=f}}).ToArray()}]);
                    var only=comparisonRows.Children.OfType<Expander>().Single();
                    only.IsExpanded=true;comparisonScroll.ScrollToTop();
                    await Snapshot(this,$"39_only_{width}_{attribute}");
                }
                Load([]);await Snapshot(this,$"40_empty_{width}");
                tabs.SelectedIndex=0;Update(sample with{Session=fixedSample with{Status="active",MesetaWarning=true,RareWarning=true}});
                await Snapshot(this,$"33_both_{width}");
                tabs.SelectedIndex=1;Load([fixedSample with{MesetaWarned=true,RareWarned=true}]);await Snapshot(this,$"34_saved_{width}");
            }
            VerifyStatisticsScreens(raw,records[1]);Log("OK statistics controls 1/0/1 and 2x10");
            WriteLines("layout.tsv",geometry);Log("END");
        }catch(Exception e){Log($"ERROR {e.GetType().Name} 0x{e.HResult:X8}");}
        finally{try{WriteLines("progress.txt",progress);}catch(IOException){}view=null;Close();}
    }
}

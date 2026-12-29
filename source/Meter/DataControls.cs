using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using Meseta.Storage;
using Meseta.Measurement;
using Microsoft.Win32;
namespace MesetaOverlayProbe;
internal sealed partial class MeterWindow
{
    readonly ComboBox historyRange=new(),historyOrder=new();
    readonly CheckBox excludeStats=new(){Tag="StatisticsExclusion",Content="統計対象から除外",Foreground=System.Windows.Media.Brushes.WhiteSmoke};
    static string BackupDir=>Path.Combine(Controller.Folder,"Backups");
    bool restoring,deleting;
    byte[] SettingsBytes(){
        Placement.SaveMain(this,prefs);
        if(overlay.IsVisible){prefs.Left=overlay.Left;prefs.Top=overlay.Top;}
        return JsonSerializer.SerializeToUtf8Bytes(prefs);
    }
    void Backup(string path){
        var settings=SettingsBytes();ctl.BackupInBackground(db=>SessionStore.BackupReadOnly(db,path,settings));
    }
    void DataControls(Panel data){
        var auto=new CheckBox{Content="定期自動バックアップ",Foreground=System.Windows.Media.Brushes.WhiteSmoke,IsChecked=prefs.AutoBackup};
        auto.Content="";auto.ToolTip="定期自動バックアップ";SettingRow(data,"定期自動バックアップ",auto,"起動時・1日1回まで・最新7世代");data.Children.Add(new Border{Height=1,Background=Brush("#37414B"),Margin=new Thickness(0,8,0,8)});auto.Click+=(_,_)=>{prefs.AutoBackup=auto.IsChecked==true;Save();};
        var backupActions=new WrapPanel();SettingRow(data,"手動バックアップ",backupActions,"指定先に履歴・設定を保存、または復元");backupActions.Children.Add(ActionButton("バックアップを作成",()=>{
            var pick=new SaveFileDialog{OverwritePrompt=false,Filter="MesetaBurst バックアップ|*.zip",FileName="MesetaBurst-"+DateTime.Now.ToString("yyyyMMdd-HHmmss")+".zip"};
            if(pick.ShowDialog(this)==true)Backup(pick.FileName);
        }));
        backupActions.Children.Add(ActionButton("バックアップから復元",()=>{
            if(!Idle())return;
            var pick=new OpenFileDialog{Filter="MesetaBurst バックアップ|*.zip"};
            if(pick.ShowDialog(this)!=true||!Confirm("現在の履歴と設定をすべて置き換えて再起動しますか？"))return;
            var before=SettingsBytes();var path=pick.FileName;
            restoring=true;IsEnabled=false;
            ctl.WithStore(store=>{
                var restore=SessionStore.ReadBackup(path);
                _=SafeLaunch.Decode(restore.Settings);
                store.Restore(restore.Rows,restore.Settings,before,path);
                Dispatcher.InvokeAsync(()=>{restart=true;restoring=false;Close();});
            },true,false);
        }));
        
    }

    bool restart;
    bool Confirm(string text,bool delete=false)=>Dialogs.Show(this,text,"MesetaBurst",MessageBoxButton.YesNo,MessageBoxImage.Question,MessageBoxResult.No,delete)==MessageBoxResult.Yes;
    bool Idle(){if(view?.Active!=true && !starting && !restoring && !deleting)return true;Dialogs.Show(this,"計測中は実行できません。");return false;}
    Checkpoint[] Chosen()=>bulk?sessions.Items.Cast<HistoryEntry>().Where(e=>checkedIds.Contains(e.Raw.Id)).Select(e=>e.Raw).ToArray():sessions.SelectedItems.Cast<HistoryEntry>().Select(x=>x.Raw).ToArray();
    void Delete(bool all){
        if(!Idle())return;
        Guid[] All()=>records.Select(x=>x.Id).Order().ToArray();
        Guid[] Targets()=>all?All():Chosen().Select(x=>x.Id).Order().ToArray();
        var expected=All();var ids=Targets();
        if(ids.Length==0||!Confirm($"計測履歴 {ids.Length} 件を削除しますか？"+(ids.Length==expected.Length?" 全件削除前に退避を作成します。":""),true))return;
        var settings=SettingsBytes();
        deleting=true;IsEnabled=false;
        ctl.WithStore(store=>{
            bool same=Dispatcher.Invoke(()=>expected.SequenceEqual(All()) && ids.SequenceEqual(Targets()) && !starting && !restoring);
            if(!same)throw new InvalidOperationException("対象が変わりました。履歴を確認して再度操作してください。");
            store.Remove(ids,expected,settings);
        },true,completed:()=>Dispatcher.InvokeAsync(()=>{deleting=false;IsEnabled=true;}));
    }
    void Export(){
        var rows=Chosen();if(rows.Length==0)return;
        var missing=rows.SelectMany(s=>new[]{(s.Conditions.Field=="","エリア"),(s.Conditions.Rank==null,"ランク"),(s.Conditions.Meseta==null,"獲得N-メセタ"),(s.Conditions.Rare==null,"レアドロップ倍率")}).Where(x=>x.Item1).Select(x=>x.Item2).Distinct().ToArray();
        if(missing.Length>0&&!Confirm("未入力項目　"+string.Join("、",missing)+"。このまま出力しますか？"))return;
        string? chosenFile=null;string folder;
        if(rows.Length==1){
            var raw=rows[0];
            var pick=new SaveFileDialog{OverwritePrompt=false,Filter="JSON|*.json",DefaultExt=".json",AddExtension=true,
                FileName=ExportName.Stem(raw,DateTimeOffset.FromUnixTimeMilliseconds(raw.Start/1000000).LocalDateTime)+".json"};
            if(pick.ShowDialog(this)!=true)return;
            chosenFile=pick.FileName;folder=Path.GetDirectoryName(chosenFile)!;
        }else{
            var pick=new OpenFolderDialog();if(pick.ShowDialog(this)!=true)return;folder=pick.FolderName;
        }
        try{
            var result=SessionExport.Write(rows,folder,chosenFile,
                path=>Confirm("このセッションの出力済みJSONを置き換えますか？\n"+path+"\n「いいえ」でこの1件をスキップします。"));
            if(result.Any(x=>x.State!=SessionExport.Status.Saved||x.Renamed||x.Notice!=null))ShowExportResult(result);
        }catch(Exception e){
            Dialogs.Show(this,$"JSONを出力できませんでした。未出力 {rows.Length} 件\n{e.Message}\n出力先を確認し、もう一度保存してください。");
        }
    }
    void ShowExportResult(SessionExport.Outcome[] result){
        int saved=result.Count(x=>x.State==SessionExport.Status.Saved);
        int declined=result.Count(x=>x.State==SessionExport.Status.Declined);
        int failed=result.Length-saved-declined;
        var dialog=new Window{Owner=this,Title="JSONの出力結果",ShowInTaskbar=false,WindowStartupLocation=WindowStartupLocation.CenterOwner,
            Width=Math.Min(550,SystemParameters.WorkArea.Width),Height=Math.Min(420,SystemParameters.WorkArea.Height)};
        ProductUi.Theme(dialog);
        var box=new DockPanel{Margin=new Thickness(18)};
        dialog.Content=box;
        var totals=Text(14);
        totals.Text=$"出力済み {saved} 件　置換を拒否 {declined} 件　未出力 {failed} 件"+
            (failed>0?"\n未出力分は原因を確認し、該当する履歴を選んでもう一度保存してください。":"");
        DockPanel.SetDock(totals,Dock.Top);box.Children.Add(totals);
        var done=new Button{Content="閉じる",IsCancel=true,IsDefault=true,HorizontalAlignment=HorizontalAlignment.Right,Margin=new Thickness(0,10,0,0)};
        done.Click+=(_,_)=>dialog.Close();DockPanel.SetDock(done,Dock.Bottom);box.Children.Add(done);
        var details=Text(13);
        details.Text=string.Join("\n\n",result.Select((item,index)=>{
            string state=item.State switch{
                SessionExport.Status.Failed=>"未出力",SessionExport.Status.Declined=>"置換を拒否",
                _=>item.Renamed?"別名で出力済み":"出力済み"};
            return $"{index+1}　{state}　{item.Id:D}\n{item.File}"+(item.Notice!=null?"\n"+item.Notice:"");
        }));
        box.Children.Add(new ScrollViewer{VerticalScrollBarVisibility=ScrollBarVisibility.Auto,Content=details});
        dialog.ShowDialog();
    }
    sealed record HistoryEntry(Checkpoint Raw){
        public bool Checked {get;set;}
        readonly Lazy<Checkpoint> projected=new(()=>IncomeCorrections.Project(Raw));
        public string Date=>DateTimeOffset.FromUnixTimeMilliseconds(Raw.Start/1000000).LocalDateTime.ToString("yy/MM/dd HH:mm",System.Globalization.CultureInfo.InvariantCulture);
        public string Boost=>Percent(Raw.Conditions.Meseta);
        public string Rare=>Percent(Raw.Conditions.Rare);
        static string Percent(decimal? n)=>n.HasValue?$"+{n.Value}%":"—";
        public string Area=>$"{Raw.Conditions.Field} {(Raw.Conditions.Rank is int r?"R"+r:"")}";
        public string Time=>Metrics.Duration(Raw.Elapsed);
        public string Income=>projected.Value.Total.Farming.ToString("N0");
        public string Hourly=>projected.Value.Hourly?.ToString("N0")??"—";
        public string State=>Metrics.Status(Raw.Status)+(ProductVersion.Supported(Raw.Specification)?"":"・旧形式");
        public override string ToString(){var s=IncomeCorrections.Project(Raw);return $"{Metrics.Date(s.Start)}　{s.Conditions.Field} {s.Conditions.Rank}　{Metrics.Duration(s.Elapsed)}　{s.Total.Farming:N0}　{s.Hourly:N0}/h　{Metrics.Status(s.Status)}";}
    }
    void FilterHistory(){
        var previous=Selected?.Id;var after=historyRange.SelectedIndex switch{1=>DateTimeOffset.Now.AddDays(-7).ToUnixTimeMilliseconds()*1000000,2=>DateTimeOffset.Now.AddDays(-30).ToUnixTimeMilliseconds()*1000000,_=>0};
        var rows=records.Where(s=>s.Start>=after);var entries=(historyOrder.SelectedIndex==1?rows.OrderBy(s=>s.Start):rows.OrderByDescending(s=>s.Start)).Select(s=>new HistoryEntry(s)).ToArray();
        refreshingSessions=true;
        try{
            sessions.ItemsSource=entries;
            if(bulk){RefreshBulk();return;}
            sessions.SelectedItem=entries.FirstOrDefault(e=>e.Raw.Id==previous)??entries.FirstOrDefault();
        }finally{refreshingSessions=false;}
        historyCount.Text=$"{entries.Length}件";CountChecked();ShowHistory();
    }
    void ResetPreferences(){
        if(!Idle()||!Confirm("アプリの設定を既定値に戻しますか？ 履歴は保持されます。"))return;
        Placement.ResetSize(this);UpdateLayout();Placement.KeepGrip(this,mainGrip);
        var defaults=new Preferences{Fields=prefs.Fields};
        Placement.SaveMain(this,defaults);
        foreach(var property in typeof(Preferences).GetProperties())if(property.CanWrite)property.SetValue(prefs,property.GetValue(defaults));
        overlay.Left=prefs.Left;overlay.Top=prefs.Top;Topmost=prefs.Pinned;PinColor();RefreshEyes();Save();
        tabs.Items.RemoveAt(4);BuildSettings(Page("設定"));tabs.SelectedIndex=4;
    }

    string lastState="";
    void LogState(MeterView state){
        string text=$"{state.Connection}　{state.Log}　{(state.ScreenWarning?"PSE認識不能":"")}　{state.Saving}";
        if(text==lastState)return;lastState=text;
        SupportLog.Add(text);
    }
    void ExportSupport(){
        var pick=new SaveFileDialog{OverwritePrompt=false,Filter="診断情報|*.txt",FileName="MesetaBurst-diagnostics.txt"};
        if(pick.ShowDialog(this)==true)try{SupportLog.Export(pick.FileName);}catch(Exception e){Dialogs.Show(this,e.Message);}
    }
    void AutomaticBackup(){
        if(!prefs.AutoBackup)return;var settings=SettingsBytes();
        ctl.BackupInBackground(db=>{
            var watch=Stopwatch.StartNew();
            if(SessionStore.Periodic(db,BackupDir,settings,DateTime.Today))SupportLog.Add($"起動　日次バックアップ作成 {watch.ElapsedMilliseconds} ms");
        });
    }
}

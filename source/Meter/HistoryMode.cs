using System.Windows;
using System.Windows.Controls;
using Meseta.Measurement;
namespace MesetaOverlayProbe;
internal sealed partial class MeterWindow
{
    bool bulk;
    DockPanel bulkOps=null!,filterBar=null!;StackPanel historyButtons=null!;
    readonly HistorySelection checkedIds=new();
    DataGridTemplateColumn? selectColumn;
    readonly TextBlock selectedCount=Text(12);
    Button? export,remove;
    void CountChecked(){
        selectedCount.Text=$"選択 {checkedIds.Count}件";
        if(export!=null)export.IsEnabled=remove!.IsEnabled=bulk?checkedIds.Count>0:Selected!=null;
    }
    StackPanel? historyPage;Button? bulkToggle,selectAll,clearAll;Border bulkLine=null!;
    readonly TrendChart historyDuty=new(true){FullPeriod=true};
    bool refreshingSessions;
    void FitColumns(){
        if(sessions.ActualWidth<=0||selectColumn==null)return;
        var sizes=LayoutRules.Columns(sessions.ActualWidth,SystemParameters.VerticalScrollBarWidth,bulk);
        for(int i=bulk?0:1;i<sizes.Length;i++)
            if(sessions.Columns[i].Width!=new DataGridLength(sizes[i]))sessions.Columns[i].Width=new DataGridLength(sizes[i]);
    }
    void SizeHistoryButtons(){
        foreach(var button in new[]{bulkToggle!,export!,remove!})button.Height=bulk?30:26;
        export!.Margin=new Thickness(0,0,bulk?9:12,0);
    }
    void ToggleBulk(){
        if(!bulk)checkedIds.Begin(Selected?.Id,sessions.SelectedIndex);
        bulk=!bulk;((Panel)historyButtons.Parent).Children.Remove(historyButtons);(bulk?bulkOps:filterBar).Children.Insert(0,historyButtons);SizeHistoryButtons();bulkLine.Visibility=bulkOps.Visibility=bulk?Visibility.Visible:Visibility.Collapsed;
        for(int i=1;i<historyPage!.Children.Count;i++)historyPage.Children[i].Visibility=bulk?Visibility.Collapsed:Visibility.Visible;
        selectAll!.Visibility=clearAll!.Visibility=selectedCount.Visibility=bulk?Visibility.Visible:Visibility.Collapsed;
        selectColumn!.Visibility=bulk?Visibility.Visible:Visibility.Collapsed;
        FitColumns();historyPage.InvalidateMeasure();bulkToggle!.Content=bulk?"閲覧に戻る":"一括操作";
        if(bulk)EndPan();sessions.Focusable=!bulk;sessions.IsTabStop=!bulk;if(bulk)sessions.SelectedItem=null;
        CountChecked();
        if(bulk){RefreshBulk();return;}
        var entries=sessions.Items.Cast<HistoryEntry>().ToArray();var restore=checkedIds.Finish(entries.Select(e=>e.Raw.Id).ToArray());sessions.SelectedItem=entries.FirstOrDefault(e=>e.Raw.Id==restore);ShowHistory();RevealSelected();
        historyCount.Text=$"{entries.Length}件";
    }
    void SetBulk(bool on){checkedIds.SelectAll(on?sessions.Items.Cast<HistoryEntry>().Select(e=>e.Raw.Id):[]);RefreshBulk();}
    void RefreshBulk(){
        var entries=sessions.Items.Cast<HistoryEntry>().ToArray();checkedIds.Filter(entries.Select(e=>e.Raw.Id));
        foreach(var e in entries)e.Checked=checkedIds.Contains(e.Raw.Id);
        sessions.Items.Refresh();
        historyCount.Text=$"{entries.Length}件";CountChecked();

    }
}

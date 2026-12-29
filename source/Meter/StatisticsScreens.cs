using System.Windows;
using System.Windows.Controls;
using Meseta.Measurement;

namespace MesetaOverlayProbe;
internal sealed partial class MeterWindow
{
    // Only called from --screenshots. Operate on the in-memory examples, never on the user's history.
    void VerifyStatisticsScreens(Checkpoint raw,Checkpoint alternate)
    {
        if(ScreenshotFolder==null)throw new InvalidOperationException();
        static void Require(bool condition){
            if(!condition)throw new InvalidOperationException("統計・比較の画面チェックに失敗しました。");
        }
        long start=DateTimeOffset.Now.AddDays(-1).ToUnixTimeMilliseconds()*1_000_000L;
        long delta=start-alternate.Start;
        var other=alternate with{
            Start=start,End=start+alternate.Elapsed,
            Conditions=alternate.Conditions with{Rank=123456,Meseta=0},
            Bursts=alternate.Bursts.Select(b=>b with{Start=b.Start+delta,End=b.End+delta}).ToArray(),
            VisualEnds=alternate.VisualEnds!.ToDictionary(p=>p.Key,p=>p.Value+delta),
            Receipts=alternate.Receipts?.Select(r=>r with{Window=r.Window with{From=r.Window.From+delta,Until=r.Window.Until+delta}}).ToArray()
        };
        tabs.SelectedIndex=2;
        statsDetail.IsExpanded=false;
        filterPanel.IsExpanded=true;
        ResetStatisticsFilters();
        Load([raw,other,other with{Id=Guid.NewGuid(),ExcludeStatistics=true}]);
        filterField.SelectedItem=raw.Conditions.Field;
        UpdateLayout();
        progression.Describe(progression.ActualWidth/2);
        Require(progression.ToolTip is string first&&first.Contains(raw.Conditions.Field)&&first.Contains("+40%"));
        filterRank.SelectedItem="123456";
        Require(progression.ToolTip==null&&selectedStatistics!.Sessions.Length==0);
        progression.Describe(progression.ActualWidth/2);
        Require(progression.ToolTip==null);
        filterField.SelectedItem=other.Conditions.Field;
        Require(progression.ToolTip==null);
        progression.Describe(progression.ActualWidth/2);
        Require(progression.ToolTip is string last&&last.Contains(other.Conditions.Field)&&last.Contains("R123456")&&last.Contains("+0%"));
        period.SelectedIndex=1;
        filterMeseta.SelectedItem="0";
        filterRare.SelectedItem="130";
        filterTag.SelectedItem="周回";
        filterPanel.IsExpanded=false;
        tabs.SelectedIndex=3;
        UpdateLayout();
        Require(chipsLine.Children.OfType<Button>().Any(b=>b.ToolTip is string text&&text.Contains("タグ")));
        foreach(var mode in Enum.GetValues<ComparisonMode>()){
            comparisonMode.SelectedIndex=(int)mode;
            foreach(var metric in Enum.GetValues<ComparisonMetric>()){
                comparisonMetric.SelectedIndex=(int)metric;
                Require((kindSelector.Visibility==Visibility.Visible)==SessionStatistics.ByAttribute(metric));
                Require(Filters().Length==6&&Filters().All(b=>b.SelectedIndex>0)&&selectedStatistics!.Sessions.Single().Id==other.Id);
                var row=comparisonRows.Children.OfType<Expander>().Single();
                row.IsExpanded=true;
                Require(row.Content!=null);
            }
        }
        tabs.SelectedIndex=2;
        Require(selectedStatistics!.Sessions.Single().Id==other.Id);
        ResetStatisticsFilters();
        Require(selectedStatistics!.Sessions.Length==2&&Filters().All(b=>b.SelectedIndex==0));
    }
}

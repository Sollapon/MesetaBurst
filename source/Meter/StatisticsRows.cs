using Meseta.Measurement;
namespace MesetaOverlayProbe;

// Both views share the same ordering, population and precision.
internal static class StatisticsRows
{
    public static IEnumerable<string[]> Complete(BurstSummary complete,bool expanded)
    {
        string[] Pair(string label,Func<AttributeSummary,string> format)=>
            [label,format(complete.Normal),format(complete.F)];
        static string Number(decimal? n,string format="N0")=>n?.ToString(format)??"—";
        yield return Pair("回数",a=>a.Count.ToString("N0"));
        yield return Pair("平均収入",a=>Number(a.MeanIncome));
        yield return Pair("平均自動売却額",a=>Number(a.MeanAuto));
        yield return Pair("自動売却割合",a=>Number(a.AutoShare,"P1"));
        yield return Pair("平均討伐数",a=>Number(a.MeanKills));
        if(!expanded)yield break;
        yield return Pair("最小討伐数",a=>Number(a.Minimum));
        yield return Pair("最大討伐数",a=>Number(a.Maximum));
        yield return Pair("1分あたりの討伐数",a=>Number(a.KillsPerMinute,"N1"));
        yield return Pair("1体あたりの収入",a=>Number(a.IncomePerKill,"N2"));
    }

    // Complete samples are the same across the two grouping methods. Neither the
    // comparison key nor the selected attribute should move the reference scale.
    public static decimal KillMaximum(BurstSummary complete)=>
        Math.Max(complete.Normal.Maximum??0,complete.F.Maximum??0);
}

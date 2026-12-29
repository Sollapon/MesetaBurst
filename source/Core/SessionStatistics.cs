using System;
using System.Collections.Generic;
using System.Linq;
namespace Meseta.Measurement;

// A selected null means 「未入力」. The default value of a filter means 「全て」.
public readonly record struct FilterOption<T>(T Value,bool Enabled=true)
{
    public bool Matches(T actual)=>!Enabled||EqualityComparer<T>.Default.Equals(Value,actual);
}

public readonly record struct StatisticsFilter(long? From=null,FilterOption<string?> Field=default,
    FilterOption<int?> Rank=default,FilterOption<decimal?> Meseta=default,FilterOption<decimal?> Rare=default,
    FilterOption<string?> Tag=default)
{
    internal bool Matches(Checkpoint row)
    {
        var c=row.Conditions;
        if(From.HasValue&&row.Start<From||!Field.Matches(string.IsNullOrWhiteSpace(c.Field)?null:c.Field)
            ||!Rank.Matches(c.Rank)||!Meseta.Matches(c.Meseta)||!Rare.Matches(c.Rare))return false;
        if(!Tag.Enabled)return true;
        string[] tags=c.Tags.Split(' ',StringSplitOptions.RemoveEmptyEntries);
        return Tag.Value==null?tags.Length==0:tags.Contains(Tag.Value);
    }
}

public enum ComparisonMode { AreaRank, Boost }
public enum ComparisonMetric
{
    OverallHourly, BurstHourly, Duty, AutoHourly, FRate,
    MeanIncome, MeanAuto, MeanKills, KillsPerMinute, IncomePerKill
}

public readonly record struct ComparisonKey(string? Area,int? Rank,decimal? Meseta,decimal? Rare)
{
    internal static ComparisonKey From(SessionConditions c,ComparisonMode mode)=>mode switch{
        ComparisonMode.AreaRank=>new(string.IsNullOrWhiteSpace(c.Field)?null:c.Field,c.Rank,null,null),
        ComparisonMode.Boost=>new(null,null,c.Meseta,c.Rare),
        _=>throw new ArgumentOutOfRangeException(nameof(mode))
    };
}
public sealed record ComparisonRow(ComparisonKey Key,StatisticsTotals Totals);
public sealed record BurstSample(long Amount,long? Auto,bool F,long? Kills=null,long KnownNs=0,int? Nominal=null);

public static class SessionStatistics
{
    // Filtering and projection happen before either view, including before grouping.
    public static StatisticsSelection Select(IEnumerable<Checkpoint> raw,StatisticsFilter filter=default)
        =>new(raw.Where(s=>s.Status is "complete" or "interrupted" && ProductVersion.Supported(s.Specification)
            &&!s.ExcludeStatistics&&filter.Matches(s)).OrderBy(s=>s.Start).ThenBy(s=>s.Id)
            .Select(IncomeCorrections.Project).ToArray());

    public static bool ByAttribute(ComparisonMetric metric)=>metric is ComparisonMetric.MeanIncome or
        ComparisonMetric.MeanAuto or ComparisonMetric.MeanKills or ComparisonMetric.KillsPerMinute or ComparisonMetric.IncomePerKill;

    public static long? IncludedAuto(Checkpoint s,int? id=null)
    {
        long? amount=IncomeCorrections.SmallResidual(s,id);
        return amount.HasValue && !IncomeCorrections.SmallIncluded(s)?0:amount;
    }
    public static BurstSample[] Samples(IEnumerable<Checkpoint> projected,Func<BurstRecord,bool> accept)
    {
        // Conflict is the F flag (or an ambiguous legacy flag). An encore-only conflict is allowed.
        return projected.SelectMany(s=>s.Bursts.Where(b=>accept(b)&&IncomeCorrections.Eligible(s,b,3)
            &&!b.Attributes.Conflict&&b.Attributes.F is "no" or "yes")
            .Select(b=>new BurstSample(b.Amount.Farming,IncludedAuto(s,b.Id),b.Attributes.F=="yes",
                b.EstimatedKills,b.KnownNs,b.NominalClass))).ToArray();
    }
    public static (decimal? Average,decimal? Share) AutoMean(IReadOnlyList<BurstSample> samples)
    {
        if(samples.Count==0||samples.Any(b=>b.Auto==null))return (null,null);
        decimal auto=samples.Sum(b=>(decimal)b.Auto!.Value),total=samples.Sum(b=>(decimal)b.Amount);
        return (auto/samples.Count,total>0?auto/total:null);
    }

}

public sealed class StatisticsSelection
{
    public Checkpoint[] Sessions {get;}
    public StatisticsTotals Totals {get;}
    public IReadOnlyDictionary<int,BurstSummary> ByNominal {get;}
    readonly Dictionary<ComparisonMode,ComparisonRow[]> groups=[];

    internal StatisticsSelection(Checkpoint[] sessions)
    {
        Sessions=sessions;
        Totals=new(sessions);
        ByNominal=Totals.Samples.GroupBy(s=>s.Nominal!.Value).OrderBy(g=>g.Key)
            .ToDictionary(g=>g.Key,g=>new BurstSummary(g.ToArray()));
    }

    public ComparisonRow[] Compare(ComparisonMode mode,ComparisonMetric metric,bool f)
    {
        if(!groups.TryGetValue(mode,out var rows))
            groups[mode]=rows=Sessions.GroupBy(s=>ComparisonKey.From(s.Conditions,mode))
                .Select(g=>new ComparisonRow(g.Key,new StatisticsTotals(g.ToArray()))).ToArray();
        return rows.OrderByDescending(row=>row.Totals.Read(metric,f).Value)
            .ThenBy(row=>row.Key.Area).ThenBy(row=>row.Key.Rank)
            .ThenBy(row=>row.Key.Meseta).ThenBy(row=>row.Key.Rare).ToArray();
    }
}

public sealed class AttributeSummary
{
    public int Count {get;}
    public decimal? MeanIncome {get;}
    public decimal? MeanAuto {get;}
    public decimal? AutoShare {get;}
    public int Known {get;}
    public long? Minimum {get;}
    public long? Maximum {get;}
    public decimal? MeanKills {get;}
    public decimal? KillsPerMinute {get;}
    public decimal? IncomePerKill {get;}

    internal AttributeSummary(BurstSample[] samples)
    {
        Count=samples.Length;
        if(Count==0)return;
        MeanIncome=samples.Sum(x=>(decimal)x.Amount)/Count;
        (MeanAuto,AutoShare)=SessionStatistics.AutoMean(samples);
        // A measured zero contributes time and income. Missing counts contribute neither.
        var known=samples.Where(x=>x.Kills.HasValue).ToArray();
        Known=known.Length;
        if(Known==0)return;
        Minimum=known.Min(x=>x.Kills);
        Maximum=known.Max(x=>x.Kills);
        decimal kills=known.Sum(x=>(decimal)x.Kills!.Value);
        decimal time=known.Sum(x=>(decimal)x.KnownNs);
        MeanKills=kills/Known;
        KillsPerMinute=time>0?kills/(time/ProductMetrics.Minute):null;
        IncomePerKill=kills>0?known.Sum(x=>(decimal)x.Amount)/kills:null;
    }
}

public sealed class BurstSummary
{
    public AttributeSummary Normal {get;}
    public AttributeSummary F {get;}
    public int Count=>Normal.Count+F.Count;
    public decimal? FRate=>Count==0?null:(decimal)F.Count/Count;
    internal BurstSummary(BurstSample[] samples)
    {
        Normal=new(samples.Where(b=>!b.F).ToArray());
        F=new(samples.Where(b=>b.F).ToArray());
    }
}

// Count is the target population. Subset is F occurrences or measured kills, when applicable.
public readonly record struct MetricReading(decimal? Value,int Count,int? Subset=null);
public sealed class StatisticsTotals
{
    public int Count {get;}
    public decimal Income {get;}
    public decimal Elapsed {get;}
    public decimal BurstIncome {get;}
    public decimal BurstNs {get;}
    public decimal NormalIncome {get;}
    public decimal NormalNs {get;}
    public decimal Extra {get;}
    public decimal Excluded {get;}
    public decimal? Auto {get;}
    public BurstSummary Complete {get;}
    internal BurstSample[] Samples {get;}

    internal StatisticsTotals(Checkpoint[] sessions)
    {
        Count=sessions.Length;
        Income=sessions.Sum(s=>(decimal)s.Total.Farming);
        Elapsed=sessions.Sum(s=>(decimal)s.Elapsed);
        BurstIncome=sessions.Sum(s=>(decimal)s.Burst.Farming);
        BurstNs=sessions.Sum(s=>(decimal)s.BurstNs);
        NormalIncome=sessions.Sum(s=>(decimal)s.Normal.Farming);
        NormalNs=sessions.Sum(s=>(decimal)s.NormalNs);
        Extra=sessions.Sum(s=>(decimal)s.SessionExtra);
        Excluded=sessions.Sum(s=>(decimal)IncomeCorrections.Excluded(s));
        var auto=sessions.Select(s=>SessionStatistics.IncludedAuto(s)).ToArray();
        Auto=Count>0&&auto.All(x=>x.HasValue)?auto.Sum(x=>(decimal)x!.Value):null;
        Samples=SessionStatistics.Samples(sessions,_=>true);
        Complete=new(Samples);
    }
    public MetricReading Read(ComparisonMetric metric,bool f=false)
    {
        var a=f?Complete.F:Complete.Normal;
        return metric switch{
            ComparisonMetric.OverallHourly=>new(HourlyRate.Raw(Income,Elapsed),Count),
            ComparisonMetric.BurstHourly=>new(HourlyRate.Raw(BurstIncome,BurstNs),Count),
            ComparisonMetric.Duty=>new(Elapsed>0?BurstNs/Elapsed:null,Count),
            ComparisonMetric.AutoHourly=>new(Auto.HasValue?HourlyRate.Raw(Auto.Value,Elapsed):null,Count),
            ComparisonMetric.FRate=>new(Complete.FRate,Complete.Count,Complete.F.Count),
            ComparisonMetric.MeanIncome=>new(a.MeanIncome,a.Count),
            ComparisonMetric.MeanAuto=>new(a.MeanAuto,a.Count),
            ComparisonMetric.MeanKills=>new(a.MeanKills,a.Count,a.Known),
            ComparisonMetric.KillsPerMinute=>new(a.KillsPerMinute,a.Count,a.Known),
            ComparisonMetric.IncomePerKill=>new(a.IncomePerKill,a.Count,a.Known),
            _=>throw new ArgumentOutOfRangeException(nameof(metric))
        };
    }
    // Preserve exact midpoint handling for hourly values, including large inputs.
    public string Display(ComparisonMetric metric,bool f=false)
    {
        decimal? value=Read(metric,f).Value;
        if(value==null)return "—";
        return metric switch{
            ComparisonMetric.OverallHourly=>HourlyRate.Rounded(Income,Elapsed)?.ToString("N0")??"—",
            ComparisonMetric.BurstHourly=>HourlyRate.Rounded(BurstIncome,BurstNs)?.ToString("N0")??"—",
            ComparisonMetric.AutoHourly=>HourlyRate.Rounded(Auto!.Value,Elapsed)?.ToString("N0")??"—",
            ComparisonMetric.Duty or ComparisonMetric.FRate=>value.Value.ToString("P1"),
            ComparisonMetric.KillsPerMinute=>value.Value.ToString("N1"),
            ComparisonMetric.IncomePerKill=>value.Value.ToString("N2"),
            _=>value.Value.ToString("N0")
        };
    }
}

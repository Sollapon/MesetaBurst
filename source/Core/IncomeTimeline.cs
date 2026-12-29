using System;
using System.Collections.Generic;
using System.Linq;

namespace Meseta.Measurement;
public readonly record struct IncomeInterval(long From, long Until, int Id, string Reason);
public sealed class IncomeTimeline(long start)
{
    private readonly Dictionary<int, (long Start, long? End, string Detail)> bursts = [];
    private readonly List<(long From, long Until)> unknown = [];
    private long? missing = start, last;
    private readonly HashSet<(long,long)> recovered=[];
    private readonly SortedSet<long> withdrawn=[];
    internal bool Recovered(IncomeInterval r)=>r.Reason=="unknown" && recovered.Contains((r.From,r.Until))
        && withdrawn.GetViewBetween(r.From,r.Until).Count==0;
    public void Frame(long at, BurstFrame frame)
    {
        // A generation cut may coincide with exactly one accepted new image.
        if(last==at && missing is long from && frame.State!="UNKNOWN"){
            if(from<at)unknown.Add((from,at));
            missing=null;
        }
        if (last is null || at > last)
        {
            if (at - last >= 2_000_000_000L)
                unknown.Add((last!.Value, at));
            if (frame.State == "UNKNOWN")
                missing ??= at;
            else if (missing.HasValue)
            {
                if(missing>start && at>missing && at-missing<2_000_000_000L)
                    recovered.Add((missing.Value,at));
                unknown.Add((missing.Value, at));
                missing = null;
            }

            last = at;
        }

        foreach (var e in frame.Events)
        {
            if (e.Kind == "BURST_END" && e.At < at && (e.Detail.StartsWith("fill_discontinuity_unresolved_incomplete", StringComparison.Ordinal) || (frame.Flag == "continuity_split" && frame.Events.Count == 1)))
                unknown.Add((e.At, at));
            Boundary(e);
        }
    }

    internal bool ContainsBurst(int id)=>bursts.ContainsKey(id);
    public void Boundary(BurstBoundary e)
    {
        if (e.Kind == "BURST_START")
        {
            bursts[e.Id] = (e.At, null, e.Detail);
            return;
        }

        if (!bursts.TryGetValue(e.Id, out var b))
            return;
        if (!b.Detail.Contains("fixed5", StringComparison.Ordinal) && e.Duration == 0 && e.At > b.Start && e.At - b.Start <= 4_000_000_000L && (e.Detail.StartsWith("fill_discontinuity_", StringComparison.Ordinal) || e.Detail.StartsWith("rainbow_lost_", StringComparison.Ordinal) || e.Detail.StartsWith("unexpected_empty_uncertain", StringComparison.Ordinal)))
        {
            withdrawn.Add(b.Start);
            unknown.Add((b.Start, e.At));
            bursts.Remove(e.Id);
        }
        else
            bursts[e.Id] = (b.Start, e.At, b.Detail);
    }

    public IncomeAllocation Finish(long end)
    {
        if (end < start)
            throw new ArgumentOutOfRangeException(nameof(end));
        var changes = new SortedDictionary<long, List<(int Id, bool Begin)>>();
        void Mark(long at, int id, bool begin)
        {
            if (!changes.TryGetValue(at, out var marks))
                changes[at] = marks = [];
            marks.Add((id, begin));
        }

        void Add(long from, long until, int id)
        {
            from = Math.Max(start, from);
            until = Math.Min(end, until);
            if (from >= until)
                return;
            Mark(from, id, true);
            Mark(until, id, false);
        }

        foreach (var(id, b)in bursts)
            Add(b.Start, b.End ?? end, id);
        foreach (var gap in unknown)
            Add(gap.From, gap.Until, -1);
        if (missing.HasValue)
            Add(missing.Value, end, -1);
        if (end - last >= 2_000_000_000L)
            Add(last!.Value, end, -1);
        changes.TryAdd(end, []);
        int missingCount = 0;
        var active = new HashSet<int>();
        List<IncomeInterval> ranges = [];
        long previous = start;
        foreach (var(at, marks)in changes)
        {
            if (at > previous)
            {
                var id = missingCount > 0 || active.Count > 1 ? -1 : active.Count == 0 ? 0 : active.First();
                string reason = missingCount > 0 ? "unknown" : active.Count > 1 ? "overlap" : id == 0 ? "nonburst" : "burst";
                if (ranges.Count > 0 && ranges[^1].Id == id)
                    ranges[^1] = ranges[^1] with
                    {
                        Until = at
                    };
                else
                    ranges.Add(new(previous, at, id, reason));
            }

            foreach (var mark in marks)
                if (mark.Id == -1)
                    missingCount += mark.Begin ? 1 : -1;
                else if (mark.Begin)
                    active.Add(mark.Id);
                else
                    active.Remove(mark.Id);
            previous = at;
        }

        return new(start, end, ranges);
    }
}

public sealed class IncomeAllocation
{
    private readonly long start, end;
    public IReadOnlyList<IncomeInterval> Intervals { get; }

    public IncomeAllocation(long start, long end, List<IncomeInterval> intervals)
    {
        this.start = start;
        this.end = end;
        Intervals = intervals.AsReadOnly();
    }

    internal IEnumerable<IncomeInterval> Overlapping(long from,long until){
        int lo=0,hi=Intervals.Count;
        while(lo<hi){
            int mid=(lo+hi)/2;
            if(Intervals[mid].Until<=from)lo=mid+1;else hi=mid;
        }
        for(int i=lo;i<Intervals.Count && Intervals[i].From<until;i++)yield return Intervals[i];
    }
    // Only a bounded gap with the same observed burst on both sides is recoverable.
    public IncomeAllocation BridgeRecoveredGaps(){
        List<IncomeInterval> result=[];
        for(int i=0;i<Intervals.Count;i++){
            var r=Intervals[i];
            if(r.Id==-1 && r.Reason=="unknown" && r.Until-r.From<2_000_000_000L && i>0 && i+1<Intervals.Count
                && Intervals[i-1].Id>0 && Intervals[i-1].Id==Intervals[i+1].Id)
                r=r with {Id=Intervals[i-1].Id,Reason="burst"};
            if(result.Count>0&&result[^1].Id==r.Id)result[^1]=result[^1] with {Until=r.Until};
            else result.Add(r);
        }
        return new(start,end,result);
    }
    public (int Id, string Reason) Locate(IncomeWindow window)
    {
        if (window.From >= window.Until)
            throw new ArgumentException("Empty income window");
        if (window.Until <= start || window.From >= end)
            return (-3, "outside_session");
        if (window.From < start || window.Until > end)
            return (-2, "session_edge");
        int lo = 0, hi = Intervals.Count;
        while (lo < hi)
        {
            int mid = lo + (hi - lo) / 2;
            if (Intervals[mid].Until <= window.From)
                lo = mid + 1;
            else
                hi = mid;
        }

        var r = Intervals[lo];
        return window.Until <= r.Until ? (r.Id, r.Reason) : (-1, "boundary_uncertain");
    }
}

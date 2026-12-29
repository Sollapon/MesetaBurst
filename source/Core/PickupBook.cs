using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Meseta.Measurement;

// Feed precedes ObserveLog. One time stamp per read, shared by its queued
// and not-yet-attributed observations. Later polls cannot restamp these rows.
internal sealed record ReadBatch {internal long? ReceivedAt;}
internal readonly record struct Observation(long At,long Price=0,string? Effect=null,int Points=0,int Minutes=0,bool Prior=false,bool Estimated=false,long Sequence=-1)
{
    internal ReadBatch? Batch {get;init;}
}

// Preserve one count per observed row before the existing monetary bins combine the second.
// Actor fields are compared only inside one ledger; never put them on the observation queue,
// diagnostics, session, export or disk. The first valid pickup identifies the target.
internal sealed class PickupBook(long start,long threshold)
{
    private readonly Dictionary<IncomeWindow,long> counts=[];
    private readonly HashSet<(long At,long Sequence)> seen=[];
    private readonly SortedSet<long> rows=[];
    private readonly List<(long From,long Until)> coverage=[];
    private readonly List<(long From,long Until)> gaps=[];
    private readonly long origin=start;
    private long polled=start;
    private long? unreadSince;
    // Count evidence is independent of boost gaps. The tail reports the
    // earliest unresolved active file, and any unread generation just lost.
    private long? unreadActivity, pendingLoss;
    private readonly List<(long From,long Until)> losses=[];
    // An active file can disappear between polls before growth is visible.
    // Bound that uncertainty to the last read and the first failed poll,
    // independently of later bursts, sibling reads and boost discontinuities.
    private readonly HashSet<ReadGap> missed = [];
    private readonly PriceContinuity prices = new();
    internal ReadBatch CurrentBatch => Batch;

    internal ReadGap MissedPoll(ActionLogReader source, long from)
    {
        var gap = new ReadGap(from, Batch);
        missed.Add(gap);
        prices.Missing(source, gap);
        return gap;
    }

    internal void Recovered(ReadGap gap)
    {
        missed.Remove(gap);
        prices.Recovered(gap);
    }

    internal void BrokenContinuation(ReadGap gap) => prices.Broken(gap);
    internal long PolledThrough=>polled;
    private ReadBatch? reading;
    private ReadBatch Batch=>reading??=new();
    private long order;
    internal readonly PriorityQueue<Observation,(long At,long Order)> Pending=new();

    public long Count(IncomeWindow window)=>counts.GetValueOrDefault(window);
    public void Add(IncomeWindow window,long price,long? sequence,string[]? fields=null,ActionLogReader? source=null)
    {
        if(window.From<origin || price<=0 || price>=threshold || sequence<0)return;
        if(sequence.HasValue && !seen.Add((window.From,sequence.Value)))return;
        counts[window]=Count(window)+1;
        // Keep late rows for income and kill counts. A late row of another
        // target cannot establish where the active target's segment began.
        if (fields != null && !Target(fields, window, source)) return;
        Pending.Enqueue(new(window.From,price){Batch=Batch},(window.Until,order++));
    }

    private readonly List<(long From,long Until)> brackets=[], pendingBrackets=[];
    internal void Bracket(long before,long after)
    {
        // Only the silent interval between two complete seconds is proven.
        // The poll must finish checking all siblings before accepting it.
        long from=before+EndRules.Second;
        if(unreadSince!=null && from<after)
            pendingBrackets.Add((from,after));
    }
    internal void NoteAccess(bool blocked,bool caughtUp,long? activeFrom,long? lostFrom,bool idle)
    {
        prices.OnlyIdleFaults = idle;
        unreadActivity=activeFrom;
        if(lostFrom is long startLoss)pendingLoss=Math.Min(startLoss,pendingLoss??startLoss);
        if(blocked)brackets.AddRange(pendingBrackets);
        pendingBrackets.Clear();
        if(blocked){unreadSince??=polled;return;}
        // A successful catch-up on the missed file covers even a finished
        // interval with no pickups. Do not retrospectively close boost gaps.
        if(caughtUp && unreadSince is long from && from<polled)coverage.Add((from,polled));
        unreadSince=null;
    }

    public void Poll(long at,bool readable,bool damaged)
    {
        bool gap = prices.Finish(reading, readable, damaged);
        if (reading != null)
        {
            reading.ReceivedAt = at;
            reading = null;
        }
        if(at<=polled)return;
        if(pendingLoss is long loss){
            losses.Add((loss,at));
            pendingLoss=null;
        }
        void Append(List<(long From,long Until)> intervals)
        {
            if(intervals.Count>0 && intervals[^1].Until==polled)
                intervals[^1]=(intervals[^1].From,at);
            else intervals.Add((polled,at));
        }
        if(readable && unreadSince==null)Append(coverage);
        if(gap)Append(gaps);
        polled=at;
    }
    public bool Observed(long from,long until)
    {
        if(from>=until)return false;
        // LiveSession already keeps actual pickups. A sibling's partial
        // coverage cannot prove zero across unread activity. A loss remains
        // local to its interval even if a different file later catches up.
        if(unreadActivity<until || pendingLoss<until)return false;
        foreach(var r in missed)
            if(r.From<until && (r.MissingAt.ReceivedAt is not long at || at>from))return false;
        foreach(var r in losses)if(r.From<until && r.Until>from)return false;
        foreach(var r in coverage)if(r.From<until && r.Until>from)return true;
        foreach(var r in brackets)if(r.From<=from && r.Until>=until)return true;
        // A late, valid non-money action is also evidence that this interval was read.
        return until-from>=EndRules.Second && rows.GetViewBetween(from,until-EndRules.Second).Count!=0;
    }
    public bool Missing(long from,long until)
    {
        foreach(var r in gaps)if(r.From<until && r.Until>from)return true;
        return false;
    }

    // Half-open outages. The cursor advances on evaluations without pickups too.
    internal (long From,long Until)? LastGap(long from,long until)
    {
        for(int i=gaps.Count-1;i>=0;i--){
            var gap=gaps[i];
            if(gap.Until<=from)break;
            if(gap.From<until)return (gap.From,Math.Min(until,gap.Until));
        }
        return null;
    }

    public void Movement(long at)=>Pending.Enqueue(new(at,Effect:"move"){Batch=Batch},(at,order++));
    private static readonly Regex Item=new(
        @"^N-(EX)?(レアドロップ倍率|トライブースト)(?:\[([0-9]{1,3})(h|m|分|時間)\])?\+([0-9]{1,3})%$",
        RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    private (string Account,string Character)? actor;
    private long lastPickup=long.MinValue, targetStart=start;
    private bool switched;
    private readonly List<((string,string) Actor,Observation Item)> waiting=[];
    private readonly HashSet<(string,string,long,long)> uses=[];

    private bool Target(string[] f, IncomeWindow window, ActionLogReader? source)
    {
        var id=(f[3],f[4]);
        if(window.From<lastPickup)return actor==id;
        bool sameActor = actor == id;
        if (source != null) prices.Supplied(source, window.From > lastPickup || !sameActor);
        lastPickup = window.From;
        if (sameActor) return true;
        if(actor!=null){
            switched=true;
            targetStart=window.From;
            Pending.Enqueue(new(window.From,Effect:"target"){Batch=Batch},(window.Until,order++));
        }
        actor=id;
        foreach(var (owner,item) in waiting)
            if(owner==id)QueueUse(item);
        waiting.Clear();
        return true;
    }
    private void QueueUse(Observation item)
    {
        var due=item.At+EndRules.Second;
        if(switched)due=Math.Max(due,targetStart+EndRules.Second);
        Pending.Enqueue(item,(due,order++));
    }
    internal void Use((string,string) owner,Observation item)
    {
        if(item.Prior && switched)return;
        if(!uses.Add((owner.Item1,owner.Item2,item.At,item.Sequence)))return;
        item=item with {Batch=Batch};
        if(actor==owner){
            if(!switched || item.At>=targetStart)QueueUse(item);
        }else if(!item.Prior || actor==null)waiting.Add((owner,item));
    }
    internal static Observation? ReadItem(string value,long at,long seq,bool prior)
    {
        if(value.Length>80)return null;
        string name;
        try{name=value.Normalize(NormalizationForm.FormKC);}
        catch(ArgumentException){return null;}
        var match=Item.Match(name);
        if(!match.Success)return null;
        int points=int.Parse(match.Groups[5].Value,CultureInfo.InvariantCulture);
        bool ex=match.Groups[1].Success;
        string effect=match.Groups[2].Value=="トライブースト"?"tri":"rare";
        if(prior && effect!="rare")return null;
        int duration=0;
        if(match.Groups[3].Success)
            duration=int.Parse(match.Groups[3].Value,CultureInfo.InvariantCulture)*
                (match.Groups[4].Value is "h" or "時間"?60:1);
        // Only these two unlabelled items have a documented hour estimate.
        else if(effect=="rare" && (ex && points==50 || !ex && points==200))duration=60;
        return new(at,Effect:ex?"ex_"+effect:effect,Points:points,Minutes:duration,
            Prior:prior,Estimated:duration>0&&!match.Groups[3].Success,Sequence:seq);
    }
    public void Observe(long at,long sequence,string[] fields)
    {
        bool prior=at<origin;
        if(!prior){
            rows.Add(at);
            if(fields[2] is "[AreaChange]" or "[ChangeArea]" or "[TransferArea]"){Movement(at);return;}
        }else if(!PriorRareUses.InRange(at,origin))return;
        if(fields[2]=="[Use]" && fields.Length>5 && ReadItem(fields[5],at,sequence,prior) is {} item)
            Use((fields[3],fields[4]),item);
    }
}

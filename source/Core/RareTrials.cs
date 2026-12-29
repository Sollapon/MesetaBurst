using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Meseta.Measurement;

// Observational only. This object receives immutable summaries and has no
// reference to the official channel, stored checkpoints or income counters.
internal sealed class RareTrials(Action<BoostEvent> emit)
{
    private readonly List<Share> samples=[];
    private readonly List<Recovery> tracked=[];
    private BoostEvent? timer;
    private BoostEvent? drift;
    private long? lastExpiry;
    private string units="";
    public string Units=>units;
    private static string Ids(IEnumerable<Share> group)=>string.Join(",",group.Select(x=>x.Id));
    private static BoostEvent Trial(BoostEvent e,string method)=>e with {
        Event="trial",Target="rare",Method=method,Before="",After="",Reason="",Basis="",Source="",
        Direction=null,Required=null,Consecutive=null,DistributionDelta=null,BaselineCount=null,
        BaselineHigh=null,BaselinePercent=null,Recent=e.Burst?.ToString()??"",TriggerAt=null
    };
    private static BoostEvent Basis(BoostEvent e,Share[] basis,bool pooled=false)
    {
        long high=basis.Sum(x=>x.High),n=basis.Sum(x=>x.Count);
        return e with {Basis=Ids(basis),BaselineCount=n,BaselineHigh=high,
            BaselinePercent=n==0?null:pooled?100m*high/n:basis.Average(x=>x.Percent)};
    }
    private static BoostEvent From(BoostEvent e,BoostEvent anchor)=>e with {
        Basis=anchor.Basis,BaselineCount=anchor.BaselineCount,BaselineHigh=anchor.BaselineHigh,
        BaselinePercent=anchor.BaselinePercent,DistributionDelta=e.Percent-anchor.BaselinePercent,
        Direction=anchor.Direction,TriggerAt=anchor.TriggerAt,Source=anchor.Method,
        RareDelta=anchor.RareDelta,ExpectedExpiry=anchor.ExpectedExpiry,UsedAt=anchor.UsedAt,Evidence=anchor.Evidence
    };
    private static bool Strong(EffectHint hint)=>hint.Strong && Math.Abs(hint.Change??0)>=50;
    private Share[] Recent()=>samples.TakeLast(3).ToArray();
    private static bool Stable(Share[] basis)=>basis.Length==3 &&
        basis.Max(x=>x.Percent)-basis.Min(x=>x.Percent)<4m;

    internal void Effects(BoostEvent e,BoostEffects effects,long at)
    {
        // An already retained diagnostic can lose its sole timing evidence.
        foreach(var track in tracked.ToArray()){
            var anchor=track.Anchor;
            if(anchor.Method!="expiry" && !(anchor.Method=="early200" && anchor.Source=="expiry"))continue;
            if(anchor.ExpectedExpiry is not long time || effects.Boundaries().Any(q=>q.At==time && q.Net<=-50))continue;
            tracked.Remove(track);
            emit(anchor with {At=e.At,Before="retained",After="withdrawn",Reason="offset_or_extended"});
        }
        if(samples.Count==0)return;
        var recent=Recent();
        long from=timer!=null?timerBasisEnd:recent[^1].End;
        var hint=effects.Between(from,at==long.MaxValue?at:at+1);
        var due=effects.LastExpiry;
        bool sufficient=Strong(hint) && hint.Change<0 && due>=from && due<=at;
        var row=Trial(e,"expiry") with {Units=units,ExpectedExpiry=due,UsedAt=hint.UsedAt,
            RareDelta=hint.Change,Evidence=hint.Evidence,ObservationAt=at};
        if(timer!=null && (!sufficient || timer.TriggerAt!=due)){
            emit(From(row,timer) with {Reason="offset_or_extended",Before="monitoring",After="cancelled",
                RareDelta=hint.Change,Evidence=hint.Evidence});
            timer=null;
        }
        if(!due.HasValue || due<from || due>at || due==lastExpiry)return;
        lastExpiry=due;
        row=Basis(row,recent) with {Direction=-1,TriggerAt=due};
        if(!sufficient || !Stable(recent)){
            emit(row with {After="held",Reason=sufficient?"unstable_basis":"net_below_50"});
            return;
        }
        if(timer==null){
            timerBasisEnd=from;
            timer=row with {After="monitoring",Reason="expected_expiry",Required=1};
            emit(timer);
        }
    }
    private long timerBasisEnd;

    // Evaluate exactly once when the 200th major price is observed. A timer
    // crossing the burst (or learned after it began) cannot justify a preview.
    internal BoostEvent Preview(BoostEvent e,long start,EffectHint hint,string? block)
    {
        var row=Trial(e,"early200") with {Comparable=false,After="held",Evidence=hint.Evidence,
            RareDelta=hint.Change,UsedAt=hint.UsedAt,ExpectedExpiry=hint.Expires};
        var basis=Recent();
        if(block==null && timer!=null && timer.TriggerAt>start)block="mixed_expiry";
        if(block==null && hint.Change.HasValue)block="mixed_effect";
        if(timer!=null || drift!=null)row=From(row,(timer??drift)!);
        else {
            row=Basis(row,basis);
            block??=Stable(basis)?"direction_unknown":"insufficient_basis";
        }
        if(block!=null)row=row with {Reason=block};
        else{
            bool pass=row.DistributionDelta*row.Direction>=12;
            row=row with {Comparable=true,After=pass?"provisional":"below",
                Reason=pass?"candidate":"below_12"};
        }
        emit(row);
        return row;
    }

    // Exact cross products implement inclusive pooled 4/3/3.5 boundaries.
    // The floating point square root is used only for the diagnostic Z column.
    internal static BoostEvent Pool(BoostEvent e,IReadOnlyList<Share> history,int k)
    {
        int split=history.Count-k;
        var row=Trial(e,"pool"+k) with {Comparable=false,After="held"};
        if(split<3)return row with {Reason="insufficient_basis"};
        var recent=history.Skip(split).ToArray();
        long n=recent.Sum(x=>x.Count),h=recent.Sum(x=>x.High);
        row=Basis(row,history.Take(split).ToArray(),true) with {Recent=Ids(recent),High=h,Count=n,Percent=n>0?100m*h/n:null};
        BigInteger n0=row.BaselineCount!.Value,h0=row.BaselineHigh!.Value;
        BigInteger n1=n,h1=h,total=n0+n1,high=h0+h1;
        if(n0==0||n1==0||high==0||high==total)return row with {Reason="zero_denominator"};
        BigInteger diff=h1*n0-h0*n1,den=n0*n1*high*(total-high),square=diff*diff*total;
        int sign=diff.Sign;
        double z=sign*Math.Sqrt((double)square/(double)den);
        string result=100*BigInteger.Abs(diff)<4*n0*n1?"pooled_below_4":
            recent.Any(s=>sign*100*(s.High*n0-h0*s.Count)<3*n0*s.Count)?"individual_below_3":
            4*square<49*den?"z_below_3_5":"candidate";
        return row with {Direction=sign,Comparable=true,Z=z,DistributionDelta=row.Percent-row.BaselinePercent,
            Reason=result,After=result=="candidate"?"candidate":"below"};
    }
    private sealed class Recovery(BoostEvent anchor)
    {
        internal readonly BoostEvent Anchor=anchor;
        internal Share? Previous;
        internal readonly HashSet<string> Pending=["recovery1","recovery2","recovery12"];
    }
    private void Track(BoostEvent anchor)
    {
        if(!tracked.Any(x=>x.Anchor.Method==anchor.Method))
            tracked.Add(new(anchor with {TriggerAt=anchor.At}));
    }
    private void Restore(BoostEvent e,Share s)
    {
        foreach(var trace in tracked){
            var anchor=trace.Anchor;
            decimal p=anchor.BaselinePercent!.Value;
            bool thisOne=Math.Abs(s.Percent-p)<=2;
            var previous=trace.Previous;
            bool each=previous is Share prior && Math.Abs(prior.Percent-p)<=2;
            var pair=previous is Share last?new[]{last,s}:new[]{s};
            long total=pair.Sum(x=>x.Count),high=pair.Sum(x=>x.High);
            decimal weighted=100m*high/total;
            foreach(string method in trace.Pending.ToArray()){
                bool single=method=="recovery1",pooled=method=="recovery12";
                bool ready=single || previous!=null;
                bool clear=ready && thisOne && (single || (pooled?Math.Abs(weighted-p)<=2:each));
                if(clear)trace.Pending.Remove(method);
                var row=From(Trial(e,method),anchor) with {Recent=single?s.Id.ToString():Ids(pair),
                    Before="candidate",After=clear?"clear":"candidate",Required=single?1:2,
                    Reason=clear?"restored":ready?"not_restored":"need_two",Comparable=ready};
                if(pooled)row=row with {Count=total,High=high,Percent=weighted,DistributionDelta=weighted-p};
                emit(row);
            }
            trace.Previous=s;
        }
        tracked.RemoveAll(x=>x.Pending.Count==0);
    }
    internal void Complete(BoostEvent e,Share s,long start,BoostEvent? early)
    {
        units=e.Units;
        bool alreadyPooled=tracked.Any(x=>x.Anchor.Method.StartsWith("pool",StringComparison.Ordinal));
        bool scheduled=timer!=null || tracked.Any(x=>x.Anchor.Method=="expiry");
        Restore(e,s);
        if(e.Before!="warning" && e.After=="warning")Track(e);
        bool mixed=timer!=null && start<timer.TriggerAt;
        if(early?.Reason=="candidate"){
            var follow=From(Trial(e,"early200"),early);
            bool valid=!mixed && follow.DistributionDelta*follow.Direction>=3;
            emit(follow with {Before="provisional",After=valid?"retained":"withdrawn",
                Reason=valid?"retained":"withdrawn"});
            if(valid)Track(early);
        }
        if(timer!=null){
            var row=From(Trial(e,"expiry"),timer) with {Required=1,Before="monitoring"};
            bool pass=!mixed && row.DistributionDelta*row.Direction>=8;
            bool restored=!mixed && Math.Abs(row.DistributionDelta!.Value)<=2;
            row=row with {Comparable=!mixed,Reason=mixed?"mixed_expiry":pass?"candidate":restored?"restored":"below_8",
                After=pass?"candidate":restored?"clear":"monitoring"};
            emit(row);
            if(pass)Track(row);
            if(pass || restored)timer=null;
        }
        // Keep a separate reference for early direction when timing is unknown.
        bool returned=drift!=null && Math.Abs(s.Percent-drift.BaselinePercent!.Value)<=2;
        if(returned)drift=null;
        var recent=Recent();
        if(!returned && !scheduled && !alreadyPooled && drift==null && Stable(recent)){
            var basis=Basis(Trial(e,"distribution"),recent);
            decimal delta=s.Percent-basis.BaselinePercent!.Value;
            if(Math.Abs(delta)>=4 && (!e.RareDelta.HasValue||Math.Abs(e.RareDelta.Value)>=20))
                drift=basis with {Direction=Math.Sign(delta),TriggerAt=e.At};
        }
        if(mixed)return;
        samples.Add(s);
        if(scheduled || alreadyPooled)return;
        for(int k=2;k<=3 && samples.Count>=k+3;k++){
            var row=Pool(e,samples,k);
            emit(row);
            if(row.Reason=="candidate"){Track(row);break;}
        }
    }
    internal void Hold(BoostEvent e)
    {
        if(timer!=null)emit(From(Trial(e,"expiry"),timer) with {After="held",Reason=e.Reason,Comparable=false});
    }
    internal void Cut(BoostEvent e,bool unitsChanged)
    {
        foreach(var trace in tracked)trace.Previous=null;
        if(!unitsChanged)return;
        if(timer!=null)emit(From(Trial(e,"expiry"),timer) with {After="held",Reason="unit_cut"});
        samples.Clear();timer=null;drift=null;
    }
    internal void Finish(BoostEvent e)
    {
        if(timer!=null)emit(From(Trial(e,"expiry"),timer) with {After="pending",Reason="unconfirmed_end"});
        foreach(var trace in tracked)
            foreach(string method in trace.Pending)
                emit(From(Trial(e,method),trace.Anchor) with {After="pending",Reason="unconfirmed_end"});
    }
}

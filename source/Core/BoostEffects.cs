using System;
using System.Collections.Generic;
using System.Linq;

namespace Meseta.Measurement;
internal readonly record struct EffectHint(int? Change,bool Strong,string Evidence,long? UsedAt,long? Expires);

// Effect time, arrival time, and pickup order are separate. Rebuild the small
// list of uses only on delivery of a new use, including a late extension.
internal sealed class BoostEffects
{
    private readonly record struct Use(Observation Item,long Seen,bool Preparation);
    private readonly record struct Effect(int Points,long Used,long? Expires,long Known,bool Estimated);
    private readonly Dictionary<string,Effect> latest=[];
    private readonly HashSet<string> expired=[];
    private readonly List<(long At,EffectHint Hint)> changes=[];
    private readonly List<Use> uses=[];
    private long through=long.MinValue;
    private long first=long.MaxValue;
    public bool Acquired {get;set;}
    public void Pickup(long at){Acquired=true;first=Math.Min(first,at);}
    internal int Revision {get;private set;}
    internal long? LastExpiry {get;private set;}

    internal IEnumerable<(long At,int Net,string Source)> Boundaries(){
        foreach(var g in changes.GroupBy(x=>x.At).OrderBy(x=>x.Key)){
            if(g.Any(x=>!x.Hint.Strong))continue;
            int net=g.Sum(x=>x.Hint.Change??0);
            if(net!=0)yield return (g.Key,net,g.Count()>1?"net_effects":g.First().Hint.Evidence);
        }
    }
    public void Advance(long now)
    {
        through=Math.Max(now,through);
        foreach(var (slot,e) in latest){
            if(e.Expires is not long due || due>now || !expired.Add(slot))continue;
            if(!Acquired || (first!=long.MaxValue && due<=first))continue;
            bool timely=e.Known<=due;
            string why=!timely?"late_use":e.Estimated?"inferred_duration":"estimated_expiry";
            changes.Add((due,new(-e.Points,timely,why,e.Used,due)));
            if(timely && (LastExpiry==null || LastExpiry<due))LastExpiry=due;
            Revision++;
        }
    }

    public EffectHint Apply(Observation item,long? knownAt=null)
    {
        long seen=knownAt??item.At;
        if(item.Sequence>=0 && uses.Any(u=>u.Item.Sequence==item.Sequence && u.Item.At==item.At))
            return new(null,false,"duplicate",item.At,null);
        var incoming=new Use(item,seen,item.Prior || !Acquired || item.At<first && first!=long.MaxValue);
        uses.Add(incoming);
        long until=Math.Max(through,item.At);
        latest.Clear();expired.Clear();changes.Clear();LastExpiry=null;
        EffectHint result=default;
        foreach(var u in uses.OrderBy(u=>u.Item.At).ThenBy(u=>u.Item.Sequence)){
            var row=u.Item;
            long at=row.At;
            Advance(at);
            string slot=row.Effect!;
            bool existing=latest.TryGetValue(slot,out var old) && !expired.Remove(slot);
            bool extend=existing && row.Points==old.Points;
            long from=extend?old.Expires??at:at;
            // The lookback cannot establish a complete history for long
            // effects. For a different amount in the same occupied slot,
            // neither the carry-over time nor replacement is guaranteed.
            bool uncertain=existing && !extend;
            long duration=row.Minutes is >0 and <=60 && !uncertain?row.Minutes*60L*EndRules.Second:0;
            long? due=duration>0 && long.MaxValue-duration>=from && (!extend || old.Expires.HasValue)?from+duration:null;
            latest[slot]=new(row.Points,at,due,u.Seen,row.Estimated || extend && old.Estimated);
            int delta=u.Preparation?0:row.Points-(existing?old.Points:0);
            var hint=new EffectHint(delta,due.HasValue && (!existing || old.Expires.HasValue),
                uncertain?"replacement_uncertain":u.Preparation?"preparation":extend?"extension":"application",at,due);
            if(!u.Preparation && !extend)changes.Add((at,hint));
            if(u==incoming)result=hint;
        }
        Advance(until);
        Revision++;
        return result;
    }
    public EffectHint Between(long from,long until)
    {
        var hits=changes.Where(e=>e.At>=from && e.At<until).OrderBy(e=>e.At).Select(e=>e.Hint).ToArray();
        if(hits.Length==0)return new(null,false,"distribution",null,null);
        if(hits.Length==1)return hits[0];
        return new(hits.Sum(e=>e.Change),hits.All(e=>e.Strong),"net_effects",hits[^1].UsedAt,hits[^1].Expires);
    }
}

using System;
using System.Collections.Generic;
using System.Linq;

namespace Meseta.Measurement;

internal sealed partial class BoostPrices
{
    // The separate floors are hypotheses used to disambiguate denominations,
    // not a substitute for evidence or a source of rare-comparison pairs.
    private sealed class Profiles(bool dext)
    {
        readonly Dictionary<long,PricePair[][]> cache=[];
        public PricePair[][] For(long gap)
        {
            if(cache.TryGetValue(gap,out var entries))return entries;
            // Within [gap/30,(gap+1)/30), each term can advance at most
            // once. Enumerate all breakpoints exactly as rational numbers.
            var values=new List<PricePair[]>();
            for(int b=25;b<=30;b++){
                if(b==29)continue;
                long n=(gap*b+29)/30;
                if(30*n>=(gap+1)*b)continue;
                long U(int basis)=>basis*n/b;
                PricePair P(long low)=>new(low,low+gap);
                long combined=U(25)+U(27);
                PricePair[] row=dext?[P(U(28)),P(U(26)),P(combined)]:[P(U(25)),P(combined+U(26)+U(28))];
                if(!values.Any(x=>x.SequenceEqual(row)))values.Add(row);
            }
            return cache[gap]=values.ToArray();
        }
        // Whole percentages in the registration field do not distinguish
        // every fractional PT composition. Never round the observed logs.
        public PricePair[] At(decimal rate)
        {
            long U(int basis)=>(long)decimal.Floor(basis*(100+rate)/100);
            long gap=U(30);
            PricePair P(long low)=>new(low,low+gap);
            long combined=U(25)+U(27);
            return dext?[P(U(28)),P(U(26)),P(combined)]:[P(U(25)),P(combined+U(26)+U(28))];
        }
        public bool Match(long low,long high)=>For(high-low).Any(row=>row.Contains(new PricePair(low,high)));
        public bool Mixed(long gap,long low,long high)=>For(gap).Any(row=>
            row.Any(p=>p.Low==low||p.High==low) && row.Any(p=>p.Low==high||p.High==high));
        // A plausible simultaneous profile containing both numbers in
        // different roles is counterevidence to treating them as a pair.
        public bool Confounded(long lo,long hi)
        {
            if(Match(lo,hi))return false;
            foreach(int basis in dext?new[]{26,28,52,56,58,82}:new[]{25,55,106,136})
                for(long gap=Math.Max(30,30*lo/basis);gap<=30*(lo+5)/basis;gap++)
                    if(Mixed(gap,lo,hi))return true;
            return false;
        }
        public bool Together(Scale a,Scale b)
        {
            if(a.Spread!=b.Spread)return false;
            return For(a.Spread).Any(row=>a.Pairs.Any(p=>row.Contains(p)) && b.Pairs.Any(p=>row.Contains(p)));
        }
    }
    private Profiles? profiles;

    // Separate from the normal-only pair clock. Count the continuous
    // suffix exactly fitting one profile when the ordinary short test
    // cannot resolve a sparsely observed low side.
    private const int SparseWindow=PairWindow*2;
    private readonly (long At,long Price)[] sparse=new (long,long)[SparseWindow];
    private int cursor,stored;
    private void ResetPrices(){
        cursor=stored=0;probe.Clear();recent.Clear();outside=0;
        unchartedStep=0;unchartedTrial=null;
    }

    // A catalog lists possible pairs. Keep independent per-session support
    // for the pairs that were actually observed in each selected cohort.
    private readonly Dictionary<Scale,Dictionary<long,int>> witnessed=[];
    private bool Witness(Scale s,long price,int count=1)
    {
        if(grid.Length==0 || !s.Units.Contains(price))return false;
        if(!witnessed.TryGetValue(s,out var seen))witnessed.Add(s,seen=[]);
        int prior=seen.GetValueOrDefault(price);
        seen[price]=Math.Min(Repeated,prior+count);
        return prior<Repeated && seen[price]==Repeated;
    }
    private void WitnessInitial(Scale s)
    {
        foreach(var row in recent)Witness(s,row.Price);
        if(expectedGap.HasValue){
            var observed=recent.Where(x=>s.Units.Contains(x.Price)).ToArray();
            Register(s,observed.Length>0?observed[0].At:last,
                Amounts(observed.GroupBy(x=>x.Price).ToDictionary(x=>x.Key,x=>x.Count())));
        }
    }
    private bool Compatible(Scale previous,Scale candidate,bool active)
    {
        if(profiles==null || !profiles.Together(previous,candidate))return false;
        if(active && compositions.ContainsKey(previous))return true;
        if(!witnessed.TryGetValue(previous,out var seen))return true;
        bool Verified(PricePair p,Dictionary<long,int> data)=>data.GetValueOrDefault(p.Low)>=Repeated &&
            data.GetValueOrDefault(p.High)>=Repeated;
        var prior=previous.Pairs.Where(p=>Verified(p,seen)).ToArray();
        var next=candidate.Pairs.Where(p=>Verified(p,counts)).ToArray();
        if(prior.Length==0 || next.Length==0)return true;
        var shapes=profiles.For(previous.Spread);
        if(shapes.Any(row=>prior.All(row.Contains)&&next.All(row.Contains)))return true;
        // The shared pair alone cannot resolve conflicting variants.
        // Require sustained evidence from incompatible roles, not a short
        // concentration of the minority population.
        int conflicting=0;
        foreach(var p in next)
            if(!shapes.Any(row=>row.Contains(p)&&prior.All(row.Contains)))
                conflicting+=counts[p.Low]+counts[p.High];
        return active && conflicting<2*Evidence;
    }
    private Scale? FitSparse(Scale? old,out long first)
    {
        first=0;
        if(profiles==null || stored<Window || cursor%PairStep!=0)return null;
        counts.Clear();
        for(int k=0;k<stored;k++){
            var price=sparse[k].Price;
            counts[price]=counts.GetValueOrDefault(price)+1;
        }
        var values=counts.Where(q=>q.Value>=Repeated).Select(q=>q.Key).Order().ToArray();
        if(values.Length<3)return null;
        Scale? best=null;
        Dictionary<long,int>? supportCounts=null;
        for(int i=0;i<values.Length;i++)for(int j=i+1;j<values.Length;j++){
            long low=values[i],high=values[j],spread=high-low;
            if(spread<30 || old?.Spread==spread)continue;
            var pair=new PricePair(low,high);
            foreach(var row in profiles.For(spread)){
                if(!row.Contains(pair))continue;
                int support=0,exclusive=0;
                long at=0;
                counts.Clear();
                for(int k=1;k<=stored;k++){
                    var r=sparse[(cursor-k+SparseWindow)%SparseWindow];long p=r.Price;
                    if(!row.Any(x=>x.Low==p||x.High==p))break;
                    counts[p]=counts.GetValueOrDefault(p)+1;
                    support++;
                    if(old==null||!old.Units.Contains(p)){exclusive++;at=r.At;}
                }
                if(support<Window || exclusive<Evidence || counts.GetValueOrDefault(low)<Repeated ||
                    counts.GetValueOrDefault(high)<Repeated || counts.Values.Count(n=>n>=Repeated)<3)continue;
                if(best?.Spread==spread)continue;
                if(best!=null)return null;
                best=candidates.FirstOrDefault(x=>x.Spread==spread&&x.Pairs.Contains(pair))
                    ?? new Scale($"observed({low}/{high})",spread*100m/30m,[pair],learned:true);
                first=at;
                supportCounts=new(counts);
            }
        }
        if(supportCounts!=null){
            counts.Clear();
            foreach(var item in supportCounts)counts[item.Key]=item.Value;
        }
        return best;
    }

    // An equal spread can also survive a genuine small change. Compare
    // independently observed, complete compositions. Never materialize an
    // unseen pair as a result of a change of order or relative prevalence.
    private readonly Dictionary<Scale,PricePair[]> compositions=[];
    private Scale Composition(PricePair[] row,long spread)=>
        grid.FirstOrDefault(s=>s.Row!.Pairs.SequenceEqual(row)) ??
        new Scale("observed("+string.Join(",",row.Select(p=>$"{p.Low}/{p.High}"))+")",
            spread*100m/30m,row,learned:true);

    private UnitChange? Reconcile(long at,Scale old)
    {
        if(profiles==null || stored<Window || cursor%PairStep!=0)return null;
        compositions.TryGetValue(old,out var prior);
        foreach(var row in profiles.For(old.Spread)){
            if(row==prior || prior==null && !old.Pairs.Any(row.Contains))continue;
            counts.Clear();
            int n=0,exclusive=0;
            long first=0;
            for(int k=1;k<=stored;k++){
                var r=sparse[(cursor-k+SparseWindow)%SparseWindow];
                if(!row.Any(p=>p.Low==r.Price||p.High==r.Price))break;
                counts[r.Price]=counts.GetValueOrDefault(r.Price)+1;
                n++;
                if(prior!=null && !prior.Any(p=>p.Low==r.Price||p.High==r.Price)){
                    first=r.At;exclusive++;
                }
            }
            if(n<Window || !row.All(p=>counts.GetValueOrDefault(p.Low)>=Repeated &&
                                         counts.GetValueOrDefault(p.High)>=Repeated))continue;
            if(prior==null){
                long start=sparse[(cursor-n+SparseWindow)%SparseWindow].At;
                var exact=Composition(row,old.Spread);
                if(exact!=old && !(old.Learned && exact.Learned)){
                    ResolveVariant(exact,start);
                    old=exact;
                }
                compositions[old]=row;
                Register(old,start,Amounts(counts),row);
                return null;
            }
            if(exclusive<2*Evidence)continue;
            int direction=Math.Sign(row.Sum(p=>p.Low)-prior.Sum(p=>p.Low));
            if(direction==0)continue;
            var next=compositions.FirstOrDefault(x=>x.Value==row).Key;
            if(next==null){
                next=Composition(row,old.Spread);
                compositions[next]=row;
                if(!groups.Contains(next))groups.Add(next);
                if(next.Learned)candidates.Add(next);
            }
            Reason="observed_composition";
            return Switch(at,old,next,next,direction,first);
        }
        return null;
    }
}

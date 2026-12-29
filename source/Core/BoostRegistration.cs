using System;
using System.Collections.Generic;
using System.Linq;

namespace Meseta.Measurement;

internal sealed partial class BoostPrices
{
    // Unit identity and the notification reference are independent. Group 0
    // identifies the first real observations, even when those are a mismatch.
    // null means inconclusive, not a reason to cancel an existing warning.
    internal int? Registration {get;private set;}
    internal int RegistrationDirection {get;private set;}
    internal long RegisteredFirst {get;private set;}
    internal string RegistrationBasis {get;private set;}="";

    // The first catalog choice can be based entirely on shared units.
    // Keep its unresolved prefix for the money comparison only. Never feed
    // those prices into pair discovery, the rare window or a group switch.
    private (long At,long Price)[] initialPrefix=[];
    private Scale? registeredScale, competingScale, moneyVariant;
    internal string MoneyName=>moneyVariant?.Name??CurrentName;
    internal string MoneySource=>moneyVariant?.Row?.Origin[0]??CurrentSource;
    internal string MoneyRates=>moneyVariant==null?CandidateRates:
        string.Join("/",moneyVariant.Rates.Select(BoostPriceTable.RateText));

    private void PrepareVariants()
    {
        if(!sameSpreadVariants || expectedRow==null)return;
        registeredScale=grid.FirstOrDefault(s=>s.Row!.Pairs.SequenceEqual(expectedRow));
        if(registeredScale==null)return;
        // Compare only a unique competitor sharing a full pair with the
        // registered composition. An unlisted rate cannot select a scale.
        foreach(var other in grid){
            if(other==registeredScale || other.Spread!=expectedGap ||
               !other.Row!.Pairs.Any(expectedRow.Contains))continue;
            if(competingScale!=null){competingScale=null;return;}
            competingScale=other;
        }
    }

    private void KeepInitialEvidence(Scale scale)
    {
        if(competingScale!=null && scale==registeredScale &&
           recent.Any(r=>!scale.Units.Contains(r.Price) && competingScale.Units.Contains(r.Price)))
            initialPrefix=recent.ToArray();
    }

    private void RecheckRegistration(Scale mapped,long price)
    {
        if(competingScale==null || (mapped!=registeredScale && mapped!=competingScale))return;
        if(initialPrefix.Length>0 && recent.Count>=Window)initialPrefix=[];
        // The money comparison may lead the population switch. A return and
        // a later relapse require the same evidence whichever scale was mapped.
        var from=moneyVariant??mapped;
        var to=from==registeredScale?competingScale:registeredScale!;
        if(from.Units.Contains(price) || !to.Units.Contains(price))return;
        foreach(var pair in to.Row!.Pairs){
            if(price!=pair.Low && price!=pair.High || from.Units.Contains(pair.Low) ||
               from.Units.Contains(pair.High))continue;
            int lo=0,hi=0,shared=0;
            bool distributed=false;
            long first=last;
            int n=recent.Count+initialPrefix.Length;
            for(int i=n-1;i>=Math.Max(0,n-Window);i--){
                var r=i<initialPrefix.Length?initialPrefix[i]:recent[i-initialPrefix.Length];
                if(!to.Units.Contains(r.Price))break;
                if(r.Price==pair.Low)lo++;
                else if(r.Price==pair.High)hi++;
                else{
                    if(from.Units.Contains(r.Price))shared++;
                    continue;
                }
                if(shared>=Repeated)distributed=true;
                first=r.At;
            }
            if(lo<Repeated || hi<Repeated)return;
            // For a run of new prices, preserve the normal population
            // transition. Only supplement it for mismatches spread among
            // repeated shared pickups, or an unresolved initial choice.
            if(mapped==registeredScale && moneyVariant==null && initialPrefix.Length==0 && !distributed)return;
            // Require both sides of one exclusive pair in the original
            // 24-pickup window. A true return needs the reverse evidence.
            var support=new Dictionary<long,int>{{pair.Low,lo},{pair.High,hi}};
            Register(to,first,Amounts(support),observed:support);
            // Keep the confirmed side even when it agrees with the population.
            // A later reversal must not depend on the initial mapping.
            moneyVariant=to;
            initialPrefix=[];
            return;
        }
    }

    private long registrationSince;
    private bool sameSpreadVariants;
    private long? expectedGap;
    private PricePair[]? expectedRow;
    private PricePair[]? roundedRow;
    private void BeginRegistration(SessionConditions conditions)
    {
        if(conditions.Meseta is not decimal rate || rate<0 || conditions.Rank==null ||
           string.IsNullOrWhiteSpace(conditions.Field))return;
        // Direct samples are less than 1,000. A larger putative spread cannot
        // equal any observed one; avoid overflowing even a legacy decimal.
        expectedGap=rate>=3300?1000:(long)decimal.Floor(30m*(100+rate)/100m);
        if(expectedGap>=1000)return;
        // Equal-gap variants only exist where multiple distinct catalog
        // compositions share the gap. Do not reinterpret off-grid inputs.
        sameSpreadVariants=grid.Count(s=>s.Spread==expectedGap)>1;
        if(profiles==null){
            if(grid==AllD1){
                PricePair Pair(int b){
                    long low=(long)decimal.Floor(b*(100+rate)/100m);
                    return new(low,low+expectedGap.Value);
                }
                expectedRow=[Pair(22),Pair(20)];
            }
            return;
        }
        expectedRow=profiles.At(rate);
        if(rate==decimal.Truncate(rate) && !candidates.Any(s=>s.Order==100+rate))
            roundedRow=profiles.At(rate+1m);
    }

    // Group observation is independent of normal-only rare pair admission.
    // At a site without a table, a single pair can support the entered
    // spread. A disagreement needs independently corroborating populations.
    private PricePair[]? unchartedTrial;
    private int unchartedStep;
    private void ObserveUncharted()
    {
        if(probe.Count==PairWindow)probe.RemoveAt(0);
        probe.Add(recent[^1]);
        Reason="unidentified_initial";
        if(++unchartedStep<PairStep)return;
        unchartedStep=0;
        var prior=unchartedTrial;
        unchartedTrial=null;
        counts.Clear();
        foreach(var r in probe)counts[r.Price]=counts.GetValueOrDefault(r.Price)+1;
        var units=counts.Where(x=>x.Value>=Repeated).Select(x=>x.Key).Order().ToArray();
        if(units.Length<2 || units.Length%2!=0 || units.Sum(x=>counts[x])*4<probe.Count*3)return;
        // The least denomination has to be a low. Test every possible
        // partner for it; reject ambiguous covers and shared endpoints.
        for(int i=1;i<units.Length;i++){
            long gap=units[i]-units[0];
            if(gap<30 || units.Length==2 && gap!=expectedGap)continue;
            var remaining=units.ToHashSet();
            var pairs=new List<PricePair>();
            foreach(long lo in units){
                if(!remaining.Remove(lo))continue;
                if(!remaining.Remove(lo+gap))break;
                pairs.Add(new(lo,lo+gap));
            }
            if(pairs.Count*2!=units.Length)continue;
            if(unchartedTrial!=null){
                Reason="initial_ambiguous";
                unchartedTrial=null;
                return;
            }
            unchartedTrial=pairs.ToArray();
        }
        if(unchartedTrial==null || prior==null || !prior.SequenceEqual(unchartedTrial))return;
        var shape=unchartedTrial;
        long spread=shape[0].High-shape[0].Low;
        var name="observed("+string.Join(",",shape.Select(p=>$"{p.Low}/{p.High}"))+")";
        var group=new Scale(name,spread*100m/30m,shape,learned:true);
        candidates.Add(group);
        groups.Add(group);
        Reason="initial_consensus";
        SetMapping(group);
        Register(group,probe.First(r=>group.Units.Contains(r.Price)).At,Amounts(counts));
        ResetPrices();
    }

    private static string Amounts(Dictionary<long,int> values)=>
        string.Join(",",values.OrderBy(x=>x.Key).Select(x=>$"{x.Key}x{x.Value}"));

    private void Register(Scale scale,long first,string evidence,PricePair[]? row=null,int shift=0,Scale? previousScale=null,
                          Dictionary<long,int>? observed=null)
    {
        if(expectedGap is not long gap)return;
        if(observed==null)moneyVariant=null;
        registrationSince=first;
        int? status=scale.Spread.CompareTo(gap);
        // A lone uncalibrated pair in an uncharted field may just be two
        // unrelated populations. Require independent corroboration, or a
        // measured transition from an already identified group.
        if(scale.Learned && scale.Pairs.Length<2 && row==null &&
           profiles?.Match(scale.Pairs[0].Low,scale.Pairs[0].High)!=true &&
           groups.Count==1 && status!=0)status=null;

        if(status==0 && row==null && expectedRow!=null && scale.Row is {} fixedRow &&
            (observed??witnessed.GetValueOrDefault(scale)) is {} seen){
            // A shared pair alone is compatible. An observed, displaced role
            // requires repeated support on both sides. Until then a prior
            // warning must survive, including a change to another mismatch.
            for(int i=0;i<fixedRow.Pairs.Length;i++){
                var p=fixedRow.Pairs[i];
                if(p.Low>=expectedRow[i].Low && p.Low<=(roundedRow??expectedRow)[i].Low)continue;
                int lo=seen.GetValueOrDefault(p.Low),hi=seen.GetValueOrDefault(p.High);
                if(lo<Repeated || hi<Repeated){
                    // A shared endpoint from the preceding scale may be
                    // present in the transition suffix. It cannot by itself
                    // establish a competing variant or invalidate a return.
                    if(sameSpreadVariants && (lo>0 && previousScale?.Units.Contains(p.Low)!=true ||
                                              hi>0 && previousScale?.Units.Contains(p.High)!=true))
                        status=null;
                    continue;
                }
                status=p.Low.CompareTo(expectedRow[i].Low);
                break;
            }
        }
        if(status==0 && row==null && scale.Learned && expectedRow!=null){
            // A small, independently validated displacement of a known pair
            // can keep the original spread. Ignore pairs belonging to another
            // role of the registered composition, including rounded variants.
            bool compatible=false;
            foreach(var p in scale.Pairs){
                if(expectedRow.Contains(p)||roundedRow?.Contains(p)==true){compatible=true;continue;}
                if(shift==0 && profiles?.Match(p.Low,p.High)!=true)continue;
                var directions=expectedRow.Where(q=>Drift(q,p.Low,p.High))
                    .Select(q=>Math.Sign(p.Low-q.Low)).Distinct().ToArray();
                if(directions.Length!=1)continue;
                if(status!=0 && status!=directions[0]){status=null;break;}
                status=directions[0];
            }
            // The old warning also survives a further shift away from its
            // reference. Ambiguity cannot be used as evidence of recovery.
            if(status==0 && !compatible)
                status=shift!=0 && shift==Registration?shift:null;
        }
        if(status==0 && expectedRow!=null && row!=null){
            // Equal spreads can hide a small shift. Compare only complete,
            // repeated compositions. A single shared pair is not proof of
            // an error in the registered rate.
            int sign=0;
            for(int i=0;i<row.Length;i++){
                long low=row[i].Low;
                if(low>=expectedRow[i].Low && low<=(roundedRow??expectedRow)[i].Low)continue;
                int d=low.CompareTo(expectedRow[i].Low);
                if(sign!=0 && sign!=d){status=null;break;}
                status=sign=d;
            }
        }
        if(Registration==status)return;
        int previous=Registration??0;
        Registration=status;
        RegistrationDirection=status is null?0:status.Value==0?-previous:status.Value;
        RegisteredFirst=first;
        RegistrationBasis=$"{scale.Name} {evidence} gap={scale.Spread} expected_gap={gap}";
    }
}

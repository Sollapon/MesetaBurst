using System;
using System.Collections.Generic;
using System.Linq;

namespace Meseta.Measurement;

internal sealed partial class BoostPrices
{
    // Evidence for mapping denominations is normal-only. No sample is
    // added to the rolling detector retroactively.
    private const int PairWindow=128, PairStep=16;
    private readonly Queue<(long At,long Price)> evidence=new(PairWindow);
    private readonly Dictionary<long,int> frequency=[];
    private HashSet<PricePair> tentative=[];
    private int added;
    internal int PairRevision {get;private set;}
    internal string PairReason {get;private set;}="awaiting_pairs";
    internal string InitialName=>Known?groups[0].Name:"";
    internal string CurrentName=>Known?groups[Group].Name:"";
    internal PricePair[] CurrentPairs {get;private set;}=[];
    // CurrentPairs includes catalog hypotheses. Only a confirmed normal
    // population feeds the rare-drop distribution.
    internal PricePair[] ActivePairs {get;private set;}=[];
    internal bool TryPair(long price,out PricePair pair,out bool high)=>
        Lookup(CurrentPairs,price,out pair,out high);

    // An outside amount can identify a competing scale before it qualifies
    // for a switch. Track just those alternatives, never deferred samples.
    // Like Qualifies, each alternative ends at an active-only amount.
    private readonly List<Scale> alternatives=[];
    private void ObserveAlternatives(Scale active,long price)
    {
        if(active.Primary.Length==0)return;
        if(active.Units.Contains(price)){
            for(int i=alternatives.Count-1;i>=0;i--)
                if(!alternatives[i].Units.Contains(price))alternatives.RemoveAt(i);
            return;
        }
        void Consider(Scale other){
            if(other.Units.Contains(price) && other.Units.Overlaps(active.Units) &&
               !alternatives.Contains(other))alternatives.Add(other);
        }
        foreach(var other in grid)Consider(other);
        foreach(var other in candidates)if(other.Learned)Consider(other);
    }

    internal bool TryRarePair(long price,out PricePair pair,out bool high)
    {
        // A changed mix can leave only one former endpoint in a stream of
        // new denominations. Preserve the learned identity for discovery,
        // but suspend comparison while no spread has current support.
        if(Reason=="ambiguous_prices" || PairReason=="pair_no_spread"){
            pair=default;high=false;return false;
        }
        if(!Lookup(ActivePairs,price,out pair,out high))return false;
        // A verified 39/81 stays usable when a variant also maps 39 to
        // 81. If even one viable alternative maps 39 to 84, neither
        // the normal window nor a scheduled or recovery test may use it.
        foreach(var other in alternatives){
            if(!other.Units.Contains(price) || other.Pairs.Contains(pair))continue;
            pair=default;high=false;return false;
        }
        return true;
    }
    private static bool Lookup(PricePair[] pairs,long price,out PricePair pair,out bool high)
    {
        foreach(var p in pairs){
            if(price!=p.Low && price!=p.High)continue;
            pair=p;high=price==p.High;return true;
        }
        pair=default;high=false;return false;
    }

    private void SetMapping(Scale scale,long? switchedAt=null){
        alternatives.Clear();
        // Normal observations in a transition can confirm a known identity,
        // never the distribution. Only new rows enter the new window.
        var confirmed=scale.Primary.Where(p=>
            evidence.Any(e=>e.Price==p.Low  && (switchedAt==null || e.At>=switchedAt)) &&
            evidence.Any(e=>e.Price==p.High && (switchedAt==null || e.At>=switchedAt))).ToArray();
        if(switchedAt.HasValue)ResetDiscovery();
        ActivePairs=confirmed;
        CurrentPairs=scale.Primary;
        PairRevision++;
        PairReason=scale.Primary.Length==0?"group_only":ActivePairs.Length!=0?"catalog":MissingPair(scale);
    }

    private void ResetDiscovery(bool pause=false){
        added=0;evidence.Clear();frequency.Clear();tentative.Clear();
        // A short-evidence timeout is not a segment change. Keep proven
        // mappings, but require fresh support for every unconfirmed pair.
        if(pause)return;
        alternatives.Clear();
        CurrentPairs=Known?groups[Group].Primary:[];
        ActivePairs=[];
        PairRevision++;
        PairReason="pair_cut";
    }

    private void PairStatus(string reason){
        if(PairReason==reason)return;
        PairReason=reason;
        PairRevision++;
    }

    private string MissingPair(Scale? scale){
        if(ActivePairs.Length!=0 && ActivePairs.Any(p=>frequency.ContainsKey(p.Low)&&frequency.ContainsKey(p.High)))
            return scale?.Primary.Length==CurrentPairs.Length?"catalog":"observed_pair";
        if(frequency.Count==0)return "pair_insufficient";
        if(scale!=null && !scale.Learned && frequency.Keys.All(scale.Units.Contains)
           && !frequency.Keys.Any(x=>TryPair(x,out _,out _)) && scale!=PartialParty)
            return "pair_auxiliary";
        if(candidates.Any(c=>!c.Learned && frequency.Keys.All(x=>c.Pairs.Any(p=>p.High==x))))
            return "pair_saturated";
        if(frequency.Count==1 || scale!=null && frequency.Keys.All(scale.Units.Contains))return "pair_one_sided";
        if(frequency.Values.Count(n=>n>=Repeated)<2)return "pair_insufficient";
        return "pair_no_spread";
    }

    private void ObservePairs(long price,SessionConditions conditions){
        if(evidence.Count==PairWindow){
            var remove=evidence.Dequeue().Price;
            if(--frequency[remove]==0)frequency.Remove(remove);
        }
        evidence.Enqueue((last,price));
        frequency[price]=frequency.GetValueOrDefault(price)+1;
        // Catalog pairs already have independent support. Confirm the two
        // denominations in normal data separately for each population.
        if(ActivePairs.Length<CurrentPairs.Length && TryPair(price,out var known,out _)
           && !ActivePairs.Contains(known) && frequency.ContainsKey(known.Low) && frequency.ContainsKey(known.High)){
            ActivePairs=[..ActivePairs,known];
            PairRevision++;
            PairReason="catalog";
        }
        if(++added<PairStep)return;
        added=0;
        Scale? scale=Known?groups[Group]:null;
        if(scale!=null && !scale.Learned && scale!=PartialParty){
            // Avoid allocating a graph when only verified denominations recur.
            int other=0;
            foreach(var entry in frequency)
                if(entry.Value>=Repeated && !scale.Units.Contains(entry.Key))other++;
            if(other<2){tentative.Clear();PairStatus(MissingPair(scale));return;}
        }
        // The two floors must not be combined. The registered spread is one
        // possible corroboration; a difference alone never identifies a rate.
        int? hint=conditions.Meseta is >=0 and <=3000
            ? (int)decimal.Floor(30m*(1m+conditions.Meseta.Value/100m)) : null;
        long? gap=scale?.Spread;
        var values=frequency.Where(x=>x.Value>=Repeated).Select(x=>x.Key).Order().ToArray();
        var possible=new Dictionary<long,List<PricePair>>();
        for(int i=0;i<values.Length;i++)for(int j=i+1;j<values.Length;j++){
            long lo=values[i],hi=values[j],d=hi-lo;
            if(d<30 || (gap!=null && d!=gap))continue;
            var candidate=new PricePair(lo,hi);
            if(scale==PartialParty){
                if(candidate!=PartialParty.Pairs[0])continue;
            }else{
                // A learned scale cannot turn known auxiliary amounts or
                // two prices from distinct roles into a comparison pair.
                if(candidates.Any(c=>!c.Learned && c.Units.Contains(lo)&&c.Units.Contains(hi)
                       && !c.Primary.Contains(candidate)))continue;
                if((scale==null || scale.Learned) && profiles?.Confounded(lo,hi)==true)continue;
                // A new population in an empirical cohort must coexist
                // with an established pair: both established endpoints must
                // recur after the new pair appears. An old gap alone might
                // accidentally link two amounts across a change of scale.
                if(scale?.Learned==true){
                    if(!scale.Pairs.Contains(candidate) && !scale.Units.Contains(lo) && !scale.Units.Contains(hi)){
                        int seen=0;
                        HashSet<long> following=[];
                        foreach(var (_,value) in evidence){
                            if(value==lo)seen|=1;
                            if(value==hi)seen|=2;
                            if(seen==3)following.Add(value);
                        }
                        if(!scale.Pairs.Any(p=>following.Contains(p.Low)&&following.Contains(p.High)))continue;
                        if(candidates.Any(c=>c!=scale && c.Units.Contains(lo)&&c.Units.Contains(hi)))continue;
                    }
                }else if(scale==null){
                    if(candidates.Any(c=>c.Units.Contains(lo)&&c.Units.Contains(hi)))continue;
                }else if(ListedElsewhere(lo,scale) || ListedElsewhere(hi,scale))continue;
                if(scale!=null && !scale.Learned && (scale.Units.Contains(lo)||scale.Units.Contains(hi)))continue;
            }
            if(!possible.TryGetValue(d,out var matches))possible.Add(d,matches=[]);
            matches.Add(candidate);
        }
        var unique=new HashSet<PricePair>();
        bool conflict=false,ambiguous=false;
        HashSet<long> contested=[];
        foreach(var (spread,pairs) in possible){
            HashSet<long> used=[];
            // Distinct spreads compete as whole hypotheses before a scale
            // has been identified. A collision in one cannot disqualify an
            // endpoint in another. An established scale has a single gap.
            contested.Clear();
            foreach(var p in pairs){
                if(!used.Add(p.Low))contested.Add(p.Low);
                if(!used.Add(p.High))contested.Add(p.High);
                if(TryPair(p.Low,out var lower,out _) && p!=lower)contested.Add(p.Low);
                if(TryPair(p.High,out var upper,out _) && p!=upper)contested.Add(p.High);
            }
            if(contested.Count>0){
                conflict=true;
                pairs.RemoveAll(p=>contested.Contains(p.Low)||contested.Contains(p.High));
                if(pairs.Count==0)continue;
            }
            if(scale==null || scale.Learned){
                // An isolated repeated pair without registration, or a
                // proportional collision with a catalog endpoint, is tentative.
                if(pairs.Count<2 && hint!=spread && (scale==null || !scale.Pairs.Contains(pairs[0])) &&
                   !(scale==null && frequency.Count==2 && candidates.Any(c=>c.Pairs.Any(p=>Drift(p,pairs[0].Low,pairs[0].High)))))continue;
                if(used.Sum(value=>frequency[value])*2<evidence.Count)continue;
            }
            // A coincidental registered gap can link two different
            // populations. Prefer multiple corroborating pairs over that
            // single edge; two fully corroborated spreads remain ambiguous.
            if(unique.Count>0){
                if(unique.Count==1 && pairs.Count>1){unique.Clear();ambiguous=false;}
                else if(unique.Count>1 && pairs.Count==1)continue;
                else {ambiguous=true;continue;}
            }
            unique.UnionWith(pairs);
        }
        if(ambiguous){conflict=true;unique.Clear();}
        if(conflict && scale!=null && CurrentPairs.Length>scale.Primary.Length){
            // Hold only the conflicting dynamic assignments. An unrelated
            // pair remains usable and keeps its own recovery evidence.
            bool Safe(PricePair p)=>scale.Primary.Contains(p)||!contested.Contains(p.Low)&&!contested.Contains(p.High);
            var safe=CurrentPairs.Where(Safe).ToArray();
            if(safe.Length!=CurrentPairs.Length){
                CurrentPairs=safe;
                ActivePairs=ActivePairs.Where(Safe).ToArray();
                PairRevision++;
            }
        }
        if(unique.Count==0){
            tentative.Clear();PairStatus(conflict?"pair_competition":possible.Count>0?"pair_insufficient":MissingPair(scale));return;
        }
        var agreed=unique.Where(tentative.Contains).ToArray();
        tentative=unique;
        if(agreed.Length==0){PairStatus(conflict?"pair_competition":"pair_first");return;}
        if(scale==null){
            // No stable catalog or proportional match. Two observations of
            // disjoint compatible pairs can supply the initial empirical scale.
            long spread=agreed[0].High-agreed[0].Low;
            if(agreed.Length<2 && hint!=spread && frequency.Count!=2){PairStatus("pair_insufficient");return;}
            decimal fallback=hint==spread ? 100m+conditions.Meseta!.Value : spread*100m/30m;
            decimal order=Calibrated(agreed[0].Low,agreed[0].High,fallback)??fallback;
            scale=new Scale("observed("+string.Join(",",agreed.Select(p=>$"{p.Low}/{p.High}"))+")",
                order,agreed,learned:true);
            candidates.Add(scale);groups.Add(scale);WitnessInitial(scale);ResetPrices();
            Reason="initial_consensus";SetMapping(scale);
        }
        // A new proposed mapping may not use an already mapped endpoint.
        // A complete, unique pair is installed once, never once per endpoint.
        foreach(var p in agreed){
            if(TryPair(p.Low,out _,out _)||TryPair(p.High,out _,out _))continue;
            if(scale.Learned && !scale.Pairs.Contains(p) &&
                (scale.Units.Contains(p.Low)||scale.Units.Contains(p.High)))continue;
            CurrentPairs=[..CurrentPairs,p];PairRevision++;
            ActivePairs=[..ActivePairs,p];
            if(scale.Learned){
                scale.Extend(p);
                outside=recent.Count(r=>!scale.Units.Contains(r.Price));
            }
        }
        PairStatus(conflict?"pair_competition":"observed_pair");
    }
    private bool ListedElsewhere(long x,Scale? active){
        foreach(var item in candidates)
            if(item!=active && item!=PartialParty && item.Units.Contains(x))return true;
        return false;
    }
}

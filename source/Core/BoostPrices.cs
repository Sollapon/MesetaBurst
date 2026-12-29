using System;
using System.Collections.Generic;
using System.Linq;

namespace Meseta.Measurement;

// First and At are respectively the first exclusive pickup in the evidence
// window and the pickup at which the test passed. Neither is presentation time.
internal readonly record struct UnitChange(long At,int Group,int Direction,string Basis,long First);
internal readonly record struct PricePair(long Low,long High);

internal sealed partial class BoostPrices
{
    // Empirical cohorts. The auxiliary populations in D2 help identify a
    // multiplier but are never included in the high-side percentage.
    private sealed class Scale(string name,decimal order,PricePair[] pairs,
                               bool knownThree=false,int major=3,bool learned=false,int primary=3)
    {
        public readonly string Name=name;
        public BoostPriceTable.Row? Row {get;init;}
        public decimal[] Rates {get;init;}=[];
        public bool Calculated=>Row?.Origin[0]=="calculated";
        public readonly decimal Order=order;
        public PricePair[] Pairs=pairs;
        public long Spread=>Pairs[0].High-Pairs[0].Low;
        public void Extend(PricePair pair){
            if(!Learned || Units.Contains(pair.Low) || Units.Contains(pair.High))return;
            Pairs=[..Pairs,pair];
            Units.Add(pair.Low);Units.Add(pair.High);
        }
        public readonly bool KnownThree=knownThree, Learned=learned;
        public readonly int Major=major;
        // The complete-burst comparison keeps its original chart. Rolling
        // windows only use population pairs approved in specification 1.82.
        public readonly PricePair[] Primary=learned?[]:pairs.Take(primary).ToArray();
        public readonly HashSet<long> Units=pairs.SelectMany(p=>new[]{p.Low,p.High}).ToHashSet();
    }
    private static Scale[] Catalog(SessionConditions c)=>(c.Field,c.Rank) switch{
        ("リテム・エルノザ",5)=>Elnoza5,
        ("デクストベース",2)=>Dext2,
        ("デクストベース",1)=>Dext1,
        _=>[]
    };

    const int Window=24, Evidence=6, Repeated=3;
    private readonly List<(long At,long Price)> recent=new(Window);
    // Retain a longer, bounded search history only for empirical cohorts
    // and the PT hypothesis. The 24-pickup outside gate remains unchanged.
    private readonly List<(long At,long Price)> probe=new(PairWindow);
    private readonly List<Scale> candidates=[];
    private readonly List<Scale> groups=[];
    private readonly Dictionary<long,int> counts=[];
    private readonly HashSet<long> shared=[],supplementary=[];
    private long last=long.MinValue;
    private bool initialized;
    private int outside;
    public int Group {get;private set;}
    public bool Known=>groups.Count>0;
    public string Reason {get;private set;}="awaiting_prices";
    public void Cut(bool pause=false){
        initialPrefix=[];
        ResetPrices();Reason="continuity_reset";ResetDiscovery(pause);
    }

    // A provisional proportional match is not proof of a rare-drop pair.
    // Only the independent same-enemy mappings in the verified catalog can
    // enter a comparison. The caller freezes these per cohort, normal/F.
    public PricePair[] Pairs(int group,Dictionary<long,long> observed)
    {
        if((uint)group>=(uint)groups.Count)return [];
        var scale=groups[group];
        if(scale.Learned || scale.Major==0)return [];
        var pairs=scale.Pairs.Take(scale.Major);
        if(!scale.KnownThree){
            pairs=pairs.Where(p=>observed.GetValueOrDefault(p.Low)>=Repeated &&
                                 observed.GetValueOrDefault(p.High)>=Repeated);
            if(scale.Major>3)
                pairs=pairs.OrderByDescending(p=>observed[p.Low]+observed[p.High]);
        }
        return pairs.Take(3).ToArray();
    }

    // Retain all prices associated with the observed scale, including minority
    // populations absent from the first few pickups. Registration alone never
    // selects a member of a known family.
    private void Start(SessionConditions conditions)
    {
        if(candidates.Count==0 && expectedGap!=null){
            // There is no catalog to distinguish a true pair from a crossing
            // of two populations. Keep discovering groups even in F.
            ObserveUncharted();
            return;
        }
        if(recent.Count<Evidence){Reason="insufficient_initial";return;}
        int best=0,runner=0,bestMatched=0;
        Scale? choice=null;
        foreach(var option in candidates){
            int score=0,matched=0,main=0;
            long first=0;
            bool distinct=false;
            foreach(var row in recent){
                if(!option.Units.Contains(row.Price)){
                    // 39 is also observed as a minority amount at +30. It
                    // neutralizes a lead, never confirms or defines a pair.
                    if(option==Dext2[0] && row.Price==39)score++;
                    continue;
                }
                if(option==PartialParty && IsMain(row.Price))main++;
                if(matched++==0)first=row.Price;
                else if(row.Price!=first)distinct=true;
                score++;
            }
            if(score>best){
                runner=best;best=score;bestMatched=matched;
                choice=distinct && matched>=Evidence && (option!=PartialParty || main>=Repeated)?option:null;
            }
            else runner=Math.Max(runner,score);
        }
        // A calculated row competes on the same samples, without adding a
        // second vote for an empirical row. Shared pairs of the same spread
        // have the same registration evidence. Retain the measured mapping
        // until repeated additional denominations distinguish the variants.
        foreach(var option in grid){
            if(!option.Calculated)continue;
            int score=0;
            long first=0;
            bool distinct=false;
            foreach(var (_,value) in recent){
                if(!option.Units.Contains(value))continue;
                if(score++==0)first=value;
                else if(value!=first)distinct=true;
            }
            if(!distinct)continue;
            if(choice?.Spread==option.Spread){
                if(score-best>=Repeated){choice=option;best=bestMatched=score;}
                continue;
            }
            if(score>best){
                runner=best;best=bestMatched=score;
                choice=score>=Evidence?option:null;
            }else runner=Math.Max(runner,score);
        }
        bool competing=choice!=null && CompetingInput(choice,bestMatched);
        if(best>=Evidence && !competing){
            if(choice==null||best-runner<Repeated){Reason="initial_ambiguous";return;}
            Reason="initial_catalog";
        }else{
            // An unlisted initial scale needs a repeated, uniquely consistent
            // pair. A registered spread is a hint, not a warning trigger.
            choice=LearnInitial(conditions);
            if(choice==null){
                if(competing)Reason="initial_ambiguous";
                return;
            }
            candidates.Add(choice);
            Reason="initial_observed";
        }
        groups.Add(choice);
        SetMapping(choice);
        WitnessInitial(choice);
        KeepInitialEvidence(choice);
        ResetPrices();
    }

    // An unlisted registration can explain a partial catalog match. Compare
    // all observed denominations, including values omitted by that catalog.
    // This may veto a tentative identification but never select a group.
    private bool CompetingInput(Scale option,int matched)
    {
        if(expectedRow==null || option.Spread==expectedGap)return false;
        bool Competes(PricePair[] row){
            int matches=0;
            foreach(var r in recent)
                foreach(var p in row)
                    if(p.Low==r.Price||p.High==r.Price){matches++;break;}
            return matched-matches<Repeated;
        }
        return Competes(expectedRow) || roundedRow!=null && Competes(roundedRow);
    }

    private static bool IsMain(long price)=>price==PartialParty.Pairs[0].Low || price==PartialParty.Pairs[0].High;
    // Count only after the last pickup exclusive to the active scale.
    // A shared price in either position may complete a validated pair.
    private bool Qualifies(Scale old,Scale target,out long first,out string reason)
    {
        first=0;reason="insufficient_transition";
        counts.Clear();
        int unique=0,distinct=0,main=0;bool newMain=false;
        long latest=0;
        var span=target.Learned && probe.Count>0 ? probe : recent;
        long spread=target.Spread;
        if(target.Learned){
            // A second population can explain an endpoint shared with the
            // old group. It can extend the suffix, never prove it alone.
            shared.Clear();supplementary.Clear();
            foreach(var row in span){
                long value=row.Price;
                if(target.Units.Contains(value))continue;
                if(!old.Units.Contains(value)){
                    shared.Add(value+spread);shared.Add(value-spread);
                }
                supplementary.Add(value+spread);supplementary.Add(value-spread);
            }
        }
        int unsupported=0,supported=0;
        for(int i=span.Count-1;i>=0;i--){
            var (at,p)=span[i];
            if(!target.Units.Contains(p)){
                if(target.Learned && (old.Units.Contains(p)?shared:supplementary).Contains(p)){
                    supported++;counts[p]=counts.GetValueOrDefault(p)+1;continue;
                }
                if(old.Units.Contains(p))break;
                unsupported++;
                continue;
            }
            supported++;
            int n=counts.GetValueOrDefault(p);
            counts[p]=n+1;
            if(target==PartialParty && IsMain(p)){
                main++;
                if(!old.Units.Contains(p))newMain=true;
            }
            if(old.Units.Contains(p))continue;
            if(unique++==0)latest=at;
            if(n==0)distinct++;
            first=at;
        }
        if(unique<Evidence || target==PartialParty && (main<Repeated || !newMain))return false;
        if(target.Learned){
            // Require at least 75% coverage; an empirical change of spread
            // requires twice the usual minimum, including supporting amounts.
            if(unsupported*3>supported)return false;
            if(old.Learned && spread!=old.Spread && supported<2*Evidence)return false;
            if(!target.Pairs.Any(pair=>counts.GetValueOrDefault(pair.Low)>=Repeated &&
                counts.GetValueOrDefault(pair.High)>=Repeated))return false;
            reason="observed_shift";return true;
        }
        // A learned scale need not have seen every population yet. Two
        // catalog prices may both belong to unobserved roles of that scale.
        // Until distinct evidence arrives, neither switch nor clear.
        if(old.Learned && profiles!=null && old.Spread!=spread){
            foreach(var row in profiles.For(old.Spread)){
                if(!old.Pairs.Any(row.Contains))continue;
                int contrary=0;
                foreach(var (price,n) in counts)
                    if(!row.Any(p=>p.Low==price || p.High==price))contrary+=n;
                if(contrary<Repeated)return false;
            }
        }
        if(distinct>=2){reason="table_shift";return true;}
        foreach(var pair in target.Pairs){
            if(old.Units.Contains(pair.Low)!=old.Units.Contains(pair.High) &&
               counts.GetValueOrDefault(pair.Low)>=Repeated && counts.GetValueOrDefault(pair.High)>=Repeated){
                reason="shared_shift";return true;
            }
        }
        if(target==groups[0] && unique>=2*Evidence && counts.Count>=2 && latest>first){
            reason="base_return";return true;
        }
        return false;
    }

    // Initial single-pair evidence can be anchored by a plausible registered
    // spread or a known population. A single amount is never sufficient.
    private Scale? LearnInitial(SessionConditions conditions)
    {
        Reason="unidentified_initial";
        counts.Clear();
        foreach(var row in recent)counts[row.Price]=counts.GetValueOrDefault(row.Price)+1;
        if(counts.Count<2)return null;
        var values=counts.Where(q=>q.Value>=Repeated).Select(q=>q.Key).Order().ToArray();
        if(values.Length!=2)return null;
        long low=values[0],high=values[1];
        if(high-low<30 || profiles!=null&&profiles.Confounded(low,high))return null;
        if(candidates.Any(c=>c.Units.Contains(low)&&c.Units.Contains(high)))return null;
        var lastPrice=recent[^1].Price;
        if(lastPrice!=low && lastPrice!=high)return null;
        decimal? order=null;
        if(conditions.Meseta is >=0 and <=3000){
            decimal registered=100+conditions.Meseta.Value;
            if(high-low==decimal.Floor(0.3m*registered))order=registered;
            // A repeated but different spread must stand on its own evidence.
            // Never force an observed pair to agree with the input field.
            else if(profiles?.Match(low,high)!=true)return null;
        }
        order=Calibrated(low,high,order);
        return order==null?null:new($"observed({low}/{high})",order.Value,[new(low,high)],learned:true);
    }

    // A one-unit proportional shift can keep the floored spread intact.
    // In that case retain the displacement from the nearest catalog group.
    private decimal? Calibrated(long low,long high,decimal? fallback)
    {
        long distance=long.MaxValue;
        decimal? order=fallback;
        foreach(var source in candidates){
            foreach(var pair in source.Pairs){
                if(!Drift(pair,low,high))continue;
                if(fallback!=null && pair.High-pair.Low!=high-low)continue;
                if(Math.Abs(pair.High-high)>=distance)continue;
                distance=Math.Abs(pair.High-high);
                order=source.Order*high/pair.High;
            }
        }
        return order;
    }

    private static bool Consistent(decimal order, PricePair anchor,long lo,long hi)
    {
        long gap=hi-lo;
        if(anchor.High-anchor.Low==gap)return true;
        // Each floored amount a has a preimage [a,a+1). For a displacement
        // a -> b, the multiplier ratio must be in (b/(a+1),(b+1)/a).
        decimal basis=order*0.3m;
        decimal lower=Math.Max(gap/basis, Math.Max((decimal)lo/(anchor.Low+1),(decimal)hi/(anchor.High+1)));
        decimal upper=Math.Min((gap+1)/basis, Math.Min((lo+1m)/anchor.Low,(hi+1m)/anchor.High));
        return lower<upper;
    }

    private static bool Drift(PricePair pair,long low,long high)=>
        low!=pair.Low && Math.Sign(low-pair.Low)==Math.Sign(high-pair.High) &&
        Math.Abs(low*pair.High-high*pair.Low)<=Math.Max(high,pair.High);

    // A common denomination is not necessarily a boundary. Derive possible
    // new spreads first, then locate the last OLD-ONLY observation separately
    // for each hypothesis. The empirical scale does not populate CurrentPairs.
    private Scale? LearnShift(Scale old,out long first)
    {
        first=0;Reason="unidentified_transition";
        counts.Clear();
        var trial=probe.Count>0?probe:recent;
        foreach(var row in trial)counts[row.Price]=counts.GetValueOrDefault(row.Price)+1;
        if(counts.Count<2)return null;
        var values=counts.Where(q=>q.Value>=Repeated).Select(q=>q.Key).Order().ToArray();
        if(values.Length<2)return null;
        Dictionary<long,List<(PricePair Pair,decimal Order)>> hypotheses=[];
        for(int a=0;a<values.Length;a++)for(int b=a+1;b<values.Length;b++){
            long lo=values[a],hi=values[b],gap=hi-lo;
            if(gap<30 || candidates.Any(c=>c.Units.Contains(lo)&&c.Units.Contains(hi)))continue;
            if(!old.Learned && Listed(lo)&&Listed(hi))continue;
            if(gap!=old.Spread&&profiles!=null&&profiles.Confounded(lo,hi))continue;
            foreach(var anchor in old.Pairs){
                if(!Drift(anchor,lo,hi) || !Consistent(old.Order,anchor,lo,hi))continue;
                if(!hypotheses.TryGetValue(gap,out var set))hypotheses.Add(gap,set=[]);
                set.Add((new(lo,hi),old.Order*hi/anchor.High));
            }
        }
        Scale? winner=null;
        foreach(var matches in hypotheses.Values){
            if(matches.Any(q=>Math.Sign(q.Order-old.Order)!=Math.Sign(matches[0].Order-old.Order)))continue;
            var pairs=matches.Select(q=>q.Pair).Distinct().ToArray();
            if(pairs.SelectMany(x=>new[]{x.Low,x.High}).Distinct().Count()!=2*pairs.Length)continue;
            var group=new Scale("observed("+string.Join(",",pairs.Select(p=>$"{p.Low}/{p.High}"))+")",
                matches[0].Order,pairs,learned:true);
            if(!group.Units.Contains(recent[^1].Price)||!Qualifies(old,group,out var since,out _))continue;
            if(winner!=null){Reason="ambiguous_prices";return null;}
            first=since;winner=group;
        }
        if(winner==null || old.Spread==winner.Spread)return winner;
        // The original cohort may have been identified from a minority
        // pair. Reuse it only when its own complete pair recurs alongside
        // the newly established, disjoint pair in this very suffix.
        Qualifies(old,winner,out _,out _);
        Scale? prior=null;
        foreach(var previous in groups){
            if(!previous.Learned || previous.Spread!=winner.Spread || previous.Units.Overlaps(winner.Units)
                || !previous.Pairs.Any(p=>counts.ContainsKey(p.Low)&&counts.ContainsKey(p.High))
                || Math.Sign(previous.Order-old.Order)!=Math.Sign(winner.Order-old.Order))continue;
            if(prior!=null){Reason="ambiguous_prices";return null;}
            prior=previous;
        }
        if(prior==null)return winner;
        foreach(var pair in winner.Pairs)prior.Extend(pair);
        return prior;
    }

    private bool Listed(long price){
        foreach(var scale in candidates)if(scale!=PartialParty && scale.Units.Contains(price))return true;
        return false;
    }

    public UnitChange? Add(long at,long price,SessionConditions conditions,bool normal=true)
    {
        if(price is <=0 or >=1000 || at<last)return null;
        if(!initialized){
            var known=Catalog(conditions);
            candidates.AddRange(known);
            grid=known==Dext1?AllD1:known==Dext2?AllD2:known==Elnoza5?AllE5:[];
            profiles=known==Dext2?new(true):known==Elnoza5?new(false):null;
            BeginRegistration(conditions);
            PrepareVariants();
            initialized=true;
        }
        if(last!=long.MinValue && at-last>10*EndRules.Second)Cut(true);
        last=at;
        if(recent.Count==Window){
            if(Known&&!groups[Group].Units.Contains(recent[0].Price))outside--;
            recent.RemoveAt(0);
        }
        recent.Add((at,price));
        if(profiles!=null){
            sparse[cursor]=(at,price);
            cursor=(cursor+1)%SparseWindow;
            if(stored<SparseWindow)stored++;
        }
        if(!Known){
            Start(conditions);
            if(!Known && FitSparse(null,out long firstFit) is Scale fitted){
                if(!fitted.Calculated && !candidates.Contains(fitted))candidates.Add(fitted);
                groups.Add(fitted);Reason="initial_profile";SetMapping(fitted);
                foreach(var r in counts)Witness(fitted,r.Key,r.Value);
                Register(fitted,firstFit,Amounts(counts));
                ResetPrices();
            }
            if(normal)ObservePairs(price,conditions);
            return null;
        }
        var old=groups[Group];
        if(Reconcile(at,old) is UnitChange composition)return composition;
        ObserveAlternatives(old,price);
        if(old.Learned || old==PartialParty){
            if(probe.Count==PairWindow)probe.RemoveAt(0);
            probe.Add((at,price));
        }
        if(!old.Units.Contains(price))outside++;
        else if(Witness(old,price) && moneyVariant==null && sameSpreadVariants && old.Row!=null && old.Spread==expectedGap &&
                expectedRow!=null && Registration is null or 0){
            // Recheck only when a denomination first reaches the evidence
            // threshold. Do not switch groups or replay rare-drop samples.
            var supportCounts=witnessed[old];
            foreach(var p in old.Row.Pairs){
                if(price!=p.Low && price!=p.High)continue;
                if(supportCounts.GetValueOrDefault(p.Low)>=Repeated && supportCounts.GetValueOrDefault(p.High)>=Repeated)
                    Register(old,registrationSince,Amounts(supportCounts));
                break;
            }
        }
        Reason=outside==0?"stable":"insufficient_transition";
        if(outside<Evidence || moneyVariant!=null)RecheckRegistration(old,price);
        if(outside<Evidence){
            if(normal)ObservePairs(price,conditions);
            return null;
        }
        Scale? selected=null;
        long first=0;
        // A single later price must not break a tie between two still
        // qualified candidates (e.g. 175 participates in two E5 cohorts).
        foreach(var candidate in candidates){
            if(candidate==old || !Qualifies(old,candidate,out var since,out string why))continue;
            if(selected!=null){Reason="ambiguous_prices";return null;}
            selected=candidate;first=since;Reason=why;
        }
        if(grid.Length!=0){
            int support=0;
            if(selected!=null){
                Qualifies(old,selected,out _,out _);
                support=counts.Values.Sum();
            }
            int runner=0;
            foreach(var option in grid){
                if(!option.Calculated || option==old || !Qualifies(old,option,out var since,out var why))continue;
                int score=counts.Values.Sum();
                if(selected?.Spread==option.Spread){
                    if(score-support<Repeated)continue;
                }else{
                    if(score<=support){runner=Math.Max(runner,score);continue;}
                    runner=support;
                }
                selected=option;first=since;Reason=why;support=score;
            }
            if(selected!=null && support-runner<Repeated){Reason="ambiguous_prices";return null;}
        }
        if(selected!=null && !selected.Units.Contains(price)){Reason="ambiguous_prices";return null;}
        if(selected==null && (!Listed(price)||old.Learned||old.Calculated||old==PartialParty)){
            selected=LearnShift(old,out first);
            if(selected!=null)Reason="observed_shift";
        }
        if(selected!=null){
            // Restore the winning evidence before resolving identity. Never
            // substitute a previous label into the observed time or amounts.
            if(!Qualifies(old,selected,out first,out _))return null;
        }else{
            selected=FitSparse(old,out first);
            if(selected!=null)Reason="observed_profile";
        }
        if(selected==null){
            if(normal)ObservePairs(price,conditions);
            return null;
        }
        // Additional evidence may resolve a provisional mapping without
        // a change of rate. This is not a second transition or a recovery.
        if(old.Row!=null && selected.Row!=null && old.Spread==selected.Spread &&
           witnessed.TryGetValue(old,out var seen) &&
           seen.All(x=>x.Value<Repeated || selected.Units.Contains(x.Key))){
            ResolveVariant(selected,first);
            return null;
        }
        var observed=selected;
        if(profiles!=null){
            if(Compatible(old,selected,true)){
                Reason="same_population";
                if(moneyVariant==null)RecheckRegistration(old,price);
                if(normal)ObservePairs(price,conditions);
                return null;
            }
            foreach(var previous in groups)
                if(Compatible(previous,selected,false)){selected=previous;break;}
        }
        int direction=decimal.Compare(selected.Order,old.Order);
        if(direction==0){Reason="ambiguous_prices";return null;}
        return Switch(at,old,selected,observed,direction,first);
    }

    private void ResolveVariant(Scale selected,long first)
    {
        if(selected.Learned && !candidates.Contains(selected))candidates.Add(selected);
        initialPrefix=[];
        groups[Group]=selected;
        witnessed.Remove(selected);
        foreach(var r in counts)Witness(selected,r.Key,r.Value);
        SetMapping(selected,first);
        Register(selected,first,Amounts(counts));
        Reason="resolved_variant";
        ResetPrices();
    }

    private UnitChange Switch(long at,Scale old,Scale selected,Scale observed,int direction,long first)
    {
        initialPrefix=[];
        if(!selected.Calculated && !candidates.Contains(selected))candidates.Add(selected);
        if(selected.Row!=null)witnessed.Remove(selected);
        foreach(var r in counts)Witness(selected,r.Key,r.Value);
        Group=groups.IndexOf(selected);
        if(Group<0){Group=groups.Count;groups.Add(selected);}
        var basis=$"{old.Name}->{observed.Name} "+string.Join(",",counts.OrderBy(x=>x.Key).Select(x=>$"{x.Key}x{x.Value}"));
        SetMapping(selected,first);
        Register(observed,first,basis,Reason=="observed_composition"?compositions[selected]:null,direction,old);
        ResetPrices();
        return new(at,Group,direction,basis,first);
    }
}

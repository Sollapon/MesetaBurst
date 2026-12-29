using System;
using System.Collections.Generic;
using System.Linq;
namespace Meseta.Measurement;

// One instance per LiveSession. All calls are serialized on the existing meter worker.
internal sealed class BoostMonitor(long start)
{
    private readonly record struct Cohort(string Field,int? Rank,decimal? Meseta,bool F,int UnitGroup);
    private readonly Dictionary<Cohort,RareChannel> channels=[];
    private BoostEffects effects=new();
    private BoostPrices prices=new();
    private readonly List<UnitChange> changes=[];
    private readonly List<long> movements=[];
    private readonly SortedSet<long> times=[];
    // One ordered, per-second sequence feeds both full counts and the prefix.
    // It contains prices only and preserves the order of same-second pickups.
    private readonly Dictionary<long,List<long>> bins=[];
    private readonly Dictionary<Cohort,RareTrials> trials=[];
    private readonly Dictionary<int,BoostEvent> previews=[];
    private int effectRevision;
    private long trialFailures;
    internal bool Compare {get;set;}=true;
    private void Diagnostic(Action action)
    {
        if(!Compare || sink==null)return;
        try{action();}
        catch(Exception){
            trialFailures++;
            Compare=false;
            Send(Row("trial","rare") with {Method="comparison",Reason="comparison_failed",After="disabled"});
        }
    }
    private RareTrials Trials(Cohort key)
    {
        if(!trials.TryGetValue(key,out var value))trials.Add(key,value=new(Send));
        return value;
    }
    private static string Units(PricePair[] pairs)=>string.Join(",",pairs.Select(p=>$"{p.Low}/{p.High}"));
    private static string Attribute(BurstRecord b)=>b.Attributes.Conflict?"unknown":
        b.Attributes.F switch {"yes"=>"F","no"=>"normal",_=>"unknown"};
    private bool started,ended;
    private bool master=true,notifyMoney=true,notifyRare=true;
    private long rawRows,received;
    // A comparison harness can mask F margins without removing currency or kills.
    internal Func<long,bool>? ExcludeRare {get;set;}
    internal void Configure(bool enabled,bool money,bool rare)
    {
        if(started)throw new InvalidOperationException("通知条件は計測開始時に確定します。");
        master=enabled;notifyMoney=money;notifyRare=rare;
    }
    private RareWindow? window;
    private bool rareEdited;
    private RareWindow Window=>window??=new RareWindow(e=>Send(e with {
        Session=session,Start=start,At=now,UnitGroup=prices.Group,PriceState=prices.Reason,
        RegisteredMeseta=conditions.Meseta,RegisteredRare=conditions.Rare
    }),conditions.Rare.GetValueOrDefault(),rareEdited,prices.CurrentName);
    private readonly Dictionary<long,int> scheduled=[];
    private long cutAt=long.MinValue;
    private void UpdateSchedule()
    {
        var next=effects.Boundaries().ToDictionary(x=>x.At);
        foreach(var at in scheduled.Keys.Where(t=>!next.ContainsKey(t)).ToArray()){
            Window.Revise(at,0,"revised");scheduled.Remove(at);
        }
        foreach(var x in next.Values){
            if(scheduled.TryGetValue(x.At,out var old) && old==x.Net)continue;
            Window.Revise(x.At,x.Net,x.Source);
            scheduled[x.At]=x.Net;
        }
    }
    private int completed,mesetaWarnings,mesetaClears;
    private long dropped,lastPrice=long.MinValue;
    // The price stream can be shared until an edit gives the two targets
    // different observation intervals. No old stream is cached on withdrawal.
    private BoostPrices moneyPrices=new();
    private SessionConditions mappingInput=new();
    private long rareFrom,moneyCutAt=long.MinValue;
    private long moneyAcceptFrom,acceptFrom,rareSegmentFrom;
    private long captureThrough,logThrough;
    private long lastExcludedFrom=long.MinValue;
    private string cutoffReason="start";
    private readonly List<Observation> deferred=[];
    private string? moneyHold;
    private bool moneyActive,rareActive,allowPrior,registered,showMoney;
    private int oldRareWarnings,oldRareClears,oldWithdrawals;
    private long oldAccepted;
    private bool Meseta=>moneyActive && showMoney;
    private bool Rare=>rareActive && (window?.Warning??false);
    private bool Pending=>rareActive && (window?.Pending??false);
    private int RareCount=>oldRareWarnings+(window?.Warnings??0);
    private int RareReturns=>oldRareClears+(window?.Clears??0);
    private int Cancellations=>oldWithdrawals+(window?.Withdrawals??0);
    private long Accepted=>oldAccepted+(window?.Total??0);
    private Action<BoostEvent>? sink;
    private Guid session;
    private SessionConditions conditions=new();
    private long now;

    private BoostEvent Row(string kind,string target="session")=>new(session,now,start,kind){
        Target=target,UnitGroup=prices.Group,PriceState=prices.Reason,RegisteredMeseta=conditions.Meseta,RegisteredRare=conditions.Rare
    };
    private void Send(BoostEvent e)
    {
        try{
            if(sink==null)return;
            bool moneyEvent=e.Target=="meseta";
            if(e.Event is "mapping" or "meseta" or "registration" or "rare"){
                e=e with {Evidence=(string.IsNullOrEmpty(e.Evidence)?"":e.Evidence+",")+
                    (moneyEvent?$"price={moneyPrices.MoneySource},rates={moneyPrices.MoneyRates}":
                                $"price={prices.CurrentSource},rates={prices.CandidateRates}")};
            }
            sink.Invoke(e with {Meseta=Meseta,Rare=Rare,Pending=Pending,MesetaWarnings=mesetaWarnings,
                MesetaClears=mesetaClears,RareWarnings=RareCount,RareClears=RareReturns,
                Notify=master,NotifyMeseta=notifyMoney,NotifyRare=notifyRare,InitialGroup=moneyEvent?moneyPrices.InitialName:prices.InitialName,
                CurrentGroup=moneyEvent || (e.Event=="end" && moneyActive && prices==moneyPrices)
                    ?moneyPrices.MoneyName:prices.CurrentName,Mapping=prices.PairReason,RawRows=rawRows,AcceptedRows=Accepted,
                Withdrawals=Cancellations,ReceivedAt=received,DiagnosticFailures=dropped,TrialFailures=trialFailures});
        }catch(Exception){dropped++;}
    }

    private string Eligibility(SessionConditions c,bool money)
    {
        if(!master)return "master_off";
        if(!(money?notifyMoney:notifyRare))return "notification_off";
        bool field=!string.IsNullOrWhiteSpace(c.Field), rank=c.Rank is >0;
        if(!field || !rank)return !field&&!rank?"missing_field_rank":!field?"missing_field":"missing_rank";
        if(money && !c.Meseta.HasValue)return "missing_meseta";
        if(!money && !c.Rare.HasValue)return "missing_rare";
        return "observe";
    }

    private void ApplyConditions(Checkpoint s)
    {
        var c=s.Conditions;
        bool initial=!started;
        if(initial)captureThrough=logThrough=start;
        bool site=c.Field!=conditions.Field || c.Rank!=conditions.Rank;
        if(!initial && !site && c.Meseta==conditions.Meseta && c.Rare==conditions.Rare)return;
        var m=Eligibility(c,true);
        var r=Eligibility(c,false);
        bool nextMoney=m=="observe",nextRare=r=="observe";
        bool resetMoney=initial || site || c.Meseta!=conditions.Meseta;
        bool resetRare=initial || site || c.Rare!=conditions.Rare || nextRare!=rareActive;
        bool wasMoney=Meseta,wasRare=Rare,wasPending=Pending;
        long since=initial?start:s.End;
        if(resetRare){
            // A retired context contributes counts and history only. Extension
            // withdrawals and measured restorations do not include edits.
            oldRareWarnings=RareCount;oldRareClears=RareReturns;
            oldWithdrawals=Cancellations;oldAccepted=Accepted;
            rareEdited=!initial;window=null;effects=new();effectRevision=0;scheduled.Clear();
            channels.Clear();trials.Clear();previews.Clear();movements.Clear();
            times.Clear();bins.Clear();changes.Clear();cutAt=long.MinValue;
            acceptFrom=initial?since:Math.Max(acceptFrom,since);rareSegmentFrom=rareFrom=since;cutoffReason=initial?"start":"edit";allowPrior=initial && nextRare;
            mappingInput=c;
            prices=new();
        }
        if(resetMoney){
            moneyAcceptFrom=initial?since:Math.Max(moneyAcceptFrom,since);registered=false;showMoney=false;moneyHold=null;moneyCutAt=long.MinValue;
            moneyPrices=resetRare?prices:new();
        }
        // A money-only edit replaces its comparison stream without
        // changing the rare mapping or its observation history.
        if(!nextRare)prices=moneyPrices;
        moneyActive=nextMoney;rareActive=nextRare;
        conditions=c;started=true;
        if(initial)Send(Row("start") with {At=start});
        void State(string target,string reason,bool warn,bool pending=false){
            Send(Row("eligibility",target) with {Reason=reason,ObservationAt=since,
                Episode=initial?"session_start":warn||pending?"edit_withdrawal":"edit",
                Scope=target=="rare" && nextRare?Window.Scope:null,
                Before=initial?"start":warn?"warning":pending?"monitoring":"normal",
                After=warn||pending?"withdrawn":reason=="observe"?"observing":"skipped",
                Evidence=initial?"start":site?"site_edit":"rate_edit",
                Basis="registered_conditions",
                ExpectedPercent=target=="rare" && c.Rare is decimal value?RareRules.Expected(value):null,
                Criteria=target=="meseta"?"direct,window=24,required=6,lead=3":RareRules.Criteria});
        }
        if(resetMoney)State("meseta",m,wasMoney);
        if(resetRare)State("rare",r,wasRare,wasPending);
        else if(r=="observe")Send(Row("eligibility","rare") with {Reason="basis_retained",ObservationAt=since});
    }

    // A movement is a point, so a log second starting exactly there is
    // ambiguous. Outages are half-open and can end on an eligible second.
    // Track this separately from unit shifts (which still need discovery).
    private void Break(long at,string reason,bool target=false,long? resume=null)
    {
        long lower=resume??(at==long.MaxValue?at:at+1);
        bool retain=!target && !resume.HasValue;
        // The movement/capture cutoff may already be later than an actual
        // ActionLog outage. That outage must still start a new comparison.
        bool money=moneyActive && lower>moneyAcceptFrom;
        bool rare=rareActive && lower>(retain?acceptFrom:rareSegmentFrom);
        if(money){
            moneyAcceptFrom=Math.Max(moneyAcceptFrom,lower);
            moneyPrices.Cut(retain);
        }
        if(target && rareActive && at>=rareFrom){
            // Two identities can change within the very same log second.
            effects=new();allowPrior=false;
            scheduled.Clear();effectRevision=0;
            rare=true;
        }
        if(!rare)return;
        acceptFrom=Math.Max(acceptFrom,lower);
        if(lower==acceptFrom)cutoffReason=reason;
        if(retain)Window.Retain("movement_retained",at);
        else{
            rareSegmentFrom=Math.Max(rareSegmentFrom,lower);
            Window.Cut(reason);
        }
        movements.Add(at);
        if(!money || prices!=moneyPrices)prices.Cut(retain);
        foreach(var channel in channels.Values)channel.Cut();
        Cut(false);
        Send(Row("movement","rare") with {Reason=reason,Consecutive=0,ObservationAt=at});
    }

    private void CompareRegistration(UnitChange? change,long at,BurstRecord? burst)
    {
        if(moneyPrices.Registration is not int direction){
            // Log a status transition, never one row per unresolved pickup.
            string hold=moneyPrices.Known?"registration_uncertain":moneyPrices.Reason;
            if(hold!=moneyHold){
                moneyHold=hold;
                Send(Row("registration","meseta") with {Reason=hold,ObservationAt=at,
                    PriceState=moneyPrices.Reason,Basis="registered_conditions",After="held"});
            }
            return;
        }
        bool resolving=moneyHold=="registration_uncertain";
        moneyHold=null;
        bool initial=!registered,before=showMoney;
        registered=true;
        showMoney=direction!=0;
        if(!before && showMoney)mesetaWarnings++;
        if(before && !showMoney)mesetaClears++;
        if(before==showMoney && (!showMoney || change==null)){
            if(initial || resolving)Send(Row("registration","meseta") with {
                Reason=initial?"initial_match":showMoney?"mismatch_continues":"registration_confirmed",ObservationAt=at,
                Units=moneyPrices.RegistrationBasis,Basis="registered_conditions",PriceState=moneyPrices.Reason});
            return;
        }
        Send(Row("meseta","meseta") with {Burst=burst?.Id,Attribute=burst==null?"":Attribute(burst),
            UnitGroup=moneyPrices.Group,PriceState=moneyPrices.Reason,Basis="registered_conditions",
            ObservationAt=at,TriggerAt=change?.First??moneyPrices.RegisteredFirst,
            Before=before?"warning":"normal",After=showMoney?"warning":"normal",
            Reason=!showMoney?"restored":initial?"initial_mismatch":"unit_transition",
            Direction=change?.Direction??moneyPrices.RegistrationDirection,
            Units=change?.Basis??moneyPrices.RegistrationBasis,Evidence=moneyPrices.Reason});
    }

    // Advance even on empty polls. Clearing a short price search leaves
    // proven pairs intact on a capture pause. A log outage also loses the
    // mapping evidence. Neither is a reason to clear an active warning.
    private void CaptureBoundary(IncomeAllocation raw,long through)
    {
        if(through<=captureThrough)return;
        foreach(var gap in raw.Overlapping(captureThrough,through)){
            // No capture yet is not a transition from a known observation.
            // Exclude these rows from normal evidence below, while letting
            // ActionLog alone identify a currency scale from session start.
            if(gap.Id>=0 || gap.From<=start)continue;
            long threshold=gap.From+2*EndRules.Second;
            long resume=Math.Min(through,gap.Until);
            if(threshold>resume)continue;
            bool money=moneyActive && resume>moneyAcceptFrom;
            bool rare=rareActive && resume>acceptFrom;
            if(money)moneyAcceptFrom=resume;
            if(rare){acceptFrom=resume;cutoffReason="capture";}
            if(threshold<=captureThrough)continue;
            if(money)moneyPrices.Cut(true);
            if(rare){
                if(!money || prices!=moneyPrices)prices.Cut(true);
                Window.Retain("capture_retained",threshold);
            }
        }
        captureThrough=through;
    }

    private void LogBoundary(PickupBook pickups,long through)
    {
        // Display refreshes and edits can run between two reads. They say
        // nothing about the unpolled interval, including its first outage.
        through=Math.Min(through,pickups.PolledThrough);
        if(through<=logThrough)return;
        if(pickups.LastGap(logThrough,through) is {} gap){
            long resume=gap.Until;
            if(gap.From>=logThrough){
                Break(resume,"discontinuity",resume:resume);
            }else{
                if(rareActive)acceptFrom=Math.Max(acceptFrom,resume);
                if(moneyActive)moneyAcceptFrom=Math.Max(moneyAcceptFrom,resume);
            }
        }
        logThrough=through;
    }

    private void Read(Observation action,Checkpoint s,PickupBook pickups,IncomeAllocation raw)
    {
        long at=action.At;
        received=action.Batch?.ReceivedAt??now;
        bool doRare=rareActive && (action.Prior ? allowPrior && at>=start-3600*EndRules.Second && at<start : at>=rareFrom);
        if(action.Effect is "move" or "target"){
            Break(at,action.Effect=="target"?"target_changed":"continuity_reset",action.Effect=="target");
            return;
        }
        if(action.Effect!=null){
            if(!doRare)return;
            effects.Advance(at);
            var hint=effects.Apply(action,now);
            Send(Row("item","rare") with {Reason=hint.Evidence,Evidence=$"{action.Effect} +{action.Points}",UsedAt=hint.UsedAt,
                Timing=(action.Prior?"prior_":"live_")+(!hint.Expires.HasValue?"unknown":action.Estimated?"inferred":"explicit"),
                ExpectedExpiry=hint.Expires,RareDelta=hint.Change});
            return;
        }
        // Counts and income belong to the ledger. Only comparison is gated.
        // In particular, Add(normal:false) is still a price observation.
        rawRows++;
        long until=at+EndRules.Second;
        LogBoundary(pickups,until);
        CaptureBoundary(raw,until);
        // Mark just the first rejection at each watermark. Repeated prices
        // stay in the ledger without flooding the diagnostic queue.
        if(doRare && at<acceptFrom && lastExcludedFrom!=acceptFrom){
            lastExcludedFrom=acceptFrom;
            Send(Row("mapping","rare") with {Reason="before_cutoff",After="excluded",ObservationAt=at,
                Evidence=$"source={cutoffReason},acceptFrom={acceptFrom},available={Window.Available}"});
        }
        doRare=doRare && at>=acceptFrom;
        bool doMoney=moneyActive && at>=moneyAcceptFrom;
        if(!doMoney && !doRare)return;
        if(doRare){
            effects.Advance(at);effects.Pickup(at);
            if(!bins.TryGetValue(at,out var list)){
                times.Add(at);
                bins[at]=list=[];
            }
            list.Add(action.Price);
        }
        // A late price can still be included in income and kills.
        if(at<lastPrice)return;
        lastPrice=at;
        if(doRare)Expiry(at);
        var burst=Array.FindLast(s.Bursts,b=>b.Start<until && (!b.End.HasValue||at<b.End));
        bool certain=(burst==null || (burst.Start<=at && (burst.End==null||burst.End>=until)
            && Attribute(burst)=="normal" && !burst.StartReason.StartsWith("partial",StringComparison.Ordinal)
            && !burst.StartReason.Contains("fixed5",StringComparison.Ordinal))) &&
            !raw.Overlapping(at,until).Any(x=>x.Id<0) &&
            !(s.YellowCandidate && burst==null);
        int revision=prices.PairRevision;
        UnitChange? shift=doRare?prices.Add(at,action.Price,mappingInput,certain && at!=cutAt):null;
        if(doMoney){
            var moneyShift=doRare && prices==moneyPrices?shift:moneyPrices.Add(at,action.Price,conditions,certain && at!=moneyCutAt);
            if(moneyShift!=null)moneyCutAt=at;
            CompareRegistration(moneyShift,at,burst);
        }
        if(!doRare)return;
        if(shift is UnitChange change){
            changes.Add(change);
            foreach(var channel in channels.Values)channel.Cut();
            Window.Cut("unit_change");
            Window.SetGroup(prices.CurrentName);
            cutAt=at;
            Cut(true);
            Send(Row("mapping","rare") with {Reason="unit_change",ObservationAt=at,
                TriggerAt=change.First,Burst=burst?.Id,Units=change.Basis,Direction=change.Direction});
            return;
        }
        if(revision!=prices.PairRevision){
            Window.SetGroup(prices.CurrentName);
            Send(Row("mapping","rare") with {ObservationAt=at,Burst=burst?.Id,Units=Units(prices.ActivePairs),Reason=prices.PairReason,Scope=Window.Scope});
        }
        if(certain && at!=cutAt && ExcludeRare?.Invoke(at)!=true && prices.TryRarePair(action.Price,out var pair,out bool high))
            Window.Add(at,pair,high,burst?.Id);
    }

    private BoostEvent Context(Cohort key)=>Row("trial","rare") with {
        Attribute=key.F?"F":"normal",UnitGroup=key.UnitGroup,Units=trials[key].Units};
    private void Cut(bool change)=>Diagnostic(()=>{
        foreach(var (key,value) in trials)value.Cut(Context(key),change);
    });

    private void Expiry(long cutoff)
    {
        if(effectRevision==effects.Revision)return;
        effectRevision=effects.Revision;
        UpdateSchedule();
        Diagnostic(()=>{
            foreach(var (key,value) in trials)
                if(key.UnitGroup==prices.Group && key.Field==conditions.Field &&
                   key.Rank==conditions.Rank && key.Meseta==mappingInput.Meseta)
                    value.Effects(Context(key),effects,cutoff);
            foreach(var (id,row) in previews.ToArray()){
                if(row is not {Reason:"candidate",Source:"expiry",TriggerAt:long due})continue;
                if(effects.Boundaries().Any(q=>q.At==due && q.Net<=-50))continue;
                var cancelled=row with {At=now,Before="provisional",After="withdrawn",Reason="offset_or_extended"};
                previews[id]=cancelled; // keep the consumed prefix; never rescore it
                Send(cancelled);
            }
        });
    }

    private void Early(Checkpoint s,PickupBook pickups,IncomeAllocation raw)
    {
        // Only a currently observable burst can produce a live preview. Never
        // substitute the final attributes of an archived burst at this point.
        if(!rareActive || s.Bursts.Length==0 || s.Bursts[^1] is not {End:null} b || previews.ContainsKey(b.Id) ||
           b.Start<rareFrom || s.End-b.Start<EndRules.Second)return;
        int group=changes.LastOrDefault(c=>c.At<b.Start).Group;
        var key=new Cohort(conditions.Field,conditions.Rank,mappingInput.Meseta,b.Attributes.F=="yes",group);
        if(!channels.TryGetValue(key,out var channel) || channel.Pairs.Length==0)return;
        var pairs=channel.Pairs;
        int all=0,n=0,high=0;
        foreach(long t in times.GetViewBetween(b.Start,s.End-EndRules.Second)){
            foreach(long price in bins[t]){
                all++;
                bool match=false;
                foreach(var pair in pairs){
                    if(price==pair.Low){match=true;break;}
                    if(price==pair.High){match=true;high++;break;}
                }
                if(!match || ++n<200)continue;
                long through=t+EndRules.Second;
                string? reason=Attribute(b)=="unknown"?"attribute_unknown":
                    b.StartReason.StartsWith("partial")||b.StartReason.Contains("fixed5")?"partial":
                    raw.Overlapping(b.Start,through).Any(r=>r.Id==-1)?"missing_capture":
                    pickups.Missing(b.Start,through)?"missing_log":
                    movements.Any(x=>x>=b.Start && x<through)?"movement":
                    changes.Any(x=>x.At>=b.Start && x.First<through)?"mixed_units":
                    all>400?"unmapped_units":high>=198?"saturated":null;
                var row=Row("trial","rare") with {Burst=b.Id,Attribute=Attribute(b),Participation="live",
                    Units=Units(pairs),UnitGroup=group,ObservationAt=t,Count=n,High=high,Percent=100m*high/n};
                previews.Add(b.Id,Trials(key).Preview(row,b.Start,effects.Between(b.Start,through),reason));
                return;
            }
        }
    }

    private void Check(Checkpoint s,BurstRecord b,PickupBook pickups,IncomeAllocation raw)
    {
        if(!rareActive || b.Start<rareFrom){
            Send(Row("burst","rare") with {Method="legacy",Burst=b.Id,Attribute=Attribute(b),Comparable=false,
                Reason=rareActive?"observation_boundary":Eligibility(conditions,false)});
            return;
        }
        long end=b.End??s.End;
        var change=changes.LastOrDefault(x=>x.At<b.Start);
        var key=new Cohort(conditions.Field,conditions.Rank,mappingInput.Meseta,b.Attributes.F=="yes",change.Group);
        if(!channels.TryGetValue(key,out var channel))channels.Add(key,channel=new());
        bool complete=IncomeCorrections.Eligible(s,b,3);
        string participation=complete?"complete":b.StartReason.Contains("fixed5")?"fixed5":
            b.StartReason.StartsWith("partial")?"partial_start":"incomplete";
        // A movement can be observed during the collection grace period of
        // the preceding burst. Recheck its position on the observation clock.
        if(movements.Any(t=>t>=channel.LastChecked && t<b.Start) ||
           changes.Any(c=>c.At>=channel.LastChecked && c.At<b.Start))channel.Cut();
        var hint=effects.Between(channel.BasisEnd>0?channel.BasisEnd:start,end);
        var e=channel.Describe(Row("burst","rare") with {Method="legacy"}) with {Burst=b.Id,UnitGroup=change.Group,
            Attribute=Attribute(b),
            Participation=participation,Comparable=false,RareDelta=hint.Change,UsedAt=hint.UsedAt,
            ExpectedExpiry=hint.Expires,Evidence=hint.Evidence};
        void Skip(string reason){
            var skipped=e with {Reason=reason};
            Send(skipped);
            Diagnostic(()=>{
                if(previews.Remove(b.Id,out var early) && early.Reason=="candidate")
                    Send(early with {At=now,Before="provisional",After="withdrawn",Reason=reason,Comparable=false});
                if(trials.TryGetValue(key,out var value))value.Hold(skipped);
            });
        }
        if(!complete){Skip(participation);return;}
        if(e.Attribute=="unknown"){Skip("attribute_unknown");return;}
        if(raw.Overlapping(b.Start,end).Any(r=>r.Id==-1)){Skip("missing_capture");return;}
        if(pickups.Missing(b.Start,end)){Skip("missing_log");return;}
        if(movements.Any(t=>t>=b.Start && t<end)){Skip("movement");return;}
        if(changes.Any(t=>t.At>=b.Start && t.First<end)){Skip("mixed_units");return;}
        var counts=new Dictionary<long,long>();
        if(end-b.Start>=EndRules.Second)
            foreach(var t in times.GetViewBetween(b.Start,end-EndRules.Second))
                foreach(long unit in bins[t])counts[unit]=counts.GetValueOrDefault(unit)+1;
        var pairs=channel.Pairs;
        if(pairs.Length==0)pairs=prices.Pairs(change.Group,counts);
        long all=counts.Values.Sum();
        if(pairs.Length==0){Skip(all<100?"insufficient_pickups":"unmapped_units");return;}
        long high=pairs.Sum(p=>counts.GetValueOrDefault(p.High));
        long n=high+pairs.Sum(p=>counts.GetValueOrDefault(p.Low));
        e=e with {Units=Units(pairs),High=high,Count=n,Percent=n==0?null:100m*high/n};
        if(n<100){Skip(all>=100?"unmapped_units":"insufficient_pickups");return;}
        if(2*n<all){Skip("unmapped_units");return;}
        if(100*high>=99*n){Skip("saturated");return;}
        channel.Pairs=pairs;
        var result=channel.Check(e,new(b.Id,end,n,high),hint);
        Send(result);
        Diagnostic(()=>{
            previews.Remove(b.Id,out var early);
            if(early!=null && (early.Attribute!=result.Attribute || early.UnitGroup!=change.Group || early.Units!=result.Units)){
                if(early.Reason=="candidate")Send(early with {At=now,Before="provisional",After="withdrawn",Reason="changed_attribute_or_units",Comparable=false});
                early=null;
            }
            if(early==null)Send(Row("trial","rare") with {Method="early200",Attribute=result.Attribute,
                Burst=b.Id,UnitGroup=change.Group,Units=result.Units,After="held",Comparable=false,
                Reason=n<200?"under_200":"no_live_sample"});
            Trials(key).Complete(result,new(b.Id,end,n,high),b.Start,early);
        });
    }

    internal Checkpoint Evaluate(Checkpoint s,PickupBook pickups,IncomeAllocation raw,long at,Action<BoostEvent>? output)
    {
        if(!ended){
            session=s.Id;now=received=at;sink=output;
            ApplyConditions(s);
            bool final=s.Status!="active";
            void Through(long cutoff){
                // Take only the currently due rows. Within one target and
                // delivery second, establish the net effects before testing
                // any price. Prices and movements retain their original order.
                while(pickups.Pending.TryPeek(out _,out var first) && first.At<=cutoff){
                    do{
                        var action=pickups.Pending.Dequeue();
                        if(action.Effect=="target"){
                            Release();
                            Read(action,s,pickups,raw);
                        }else if(action.Effect is null or "move")deferred.Add(action);
                        else Read(action,s,pickups,raw);
                    }while(pickups.Pending.TryPeek(out _,out var next) && next.At==first.At);
                    Release();
                }
                received=now;
                LogBoundary(pickups,cutoff);
                CaptureBoundary(raw,cutoff);
                if(rareActive){effects.Advance(cutoff);Expiry(cutoff);}
            }
            void Release(){
                foreach(var row in deferred)Read(row,s,pickups,raw);
                deferred.Clear();
            }
            foreach(var b in s.Bursts){
                if(b.Id<=completed)continue;
                if(!final && (b.End==null || b.Id==s.Current || s.End-b.End<3*EndRules.Second))break;
                Through(b.End??s.End);
                Check(s,b,pickups,raw);
                completed=b.Id;
            }
            Through(s.End);
            window?.Flush();
            if(!final)Diagnostic(()=>Early(s,pickups,raw));
            if(final){
                Diagnostic(()=>{
                    foreach(var (key,value) in trials)value.Finish(Context(key));
                    foreach(var preview in previews.Values)
                        if(preview.Reason=="candidate")Send(preview with {At=now,After="withdrawn",Reason="incomplete_end"});
                });
                if(rareActive){Window.SetGroup(prices.CurrentName);Window.Finish(s.End);}
                if(moneyActive && !registered)Send(Row("registration","meseta") with {
                    Reason=moneyPrices.Known?"registration_uncertain":moneyPrices.Reason,After="unresolved"});
                if(rareActive && (!Window.Supported || Window.Available<400))Send(Row("mapping","rare") with {
                    Reason=!prices.Known?"unknown_group":!Window.Supported?Window.Scope:prices.ActivePairs.Length==0?prices.PairReason:"under_400",
                    Scope=Window.Scope,Count=Window.Available,Evidence=prices.PairReason,After="unresolved"});
                ended=true;
                Send(Row("end") with {MeasurementEnd=s.End,Reason=Pending?"pending":"finished",
                    After=Meseta||Rare?"unresolved":Pending?"held":"finished"});
            }
        }
        return s with {MesetaWarning=Meseta,RareWarning=Rare,MesetaWarned=mesetaWarnings>0,RareWarned=RareCount>0};
    }
}

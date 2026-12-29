using System;
using System.Collections.Generic;
using System.Linq;
namespace Meseta.Measurement;

public sealed record BurstRecord(int Id,long Start,long? End,string StartReason,string? EndReason,double? Nominal,NoticeAttributes Attributes,Income Amount,long KnownNs,int? GroupId=null,int? PreviousBurst=null,string? GroupEncore=null,int? NominalClass=null)
{
    public long? EstimatedKills {get;init;}
}
public sealed record Candidate(IncomeWindow Window,long Original,int Allocation);
public sealed record Checkpoint(Guid Id,long Version,string Status,long Start,long End,long Threshold,Income Total,Income Burst,Income Normal,Income Unknown,Income Edge,Income Outside,long BurstNs,long NormalNs,long UnknownNs,BurstRecord[] Bursts,Candidate[] Candidates,int? Current,long? Remaining,long ReadErrors,long Resets)
{
    public bool MesetaWarning {get;init;}
    public bool RareWarning {get;init;}
    public bool MesetaWarned {get;init;}
    public bool RareWarned {get;init;}
    public Dictionary<int,long>? VisualEnds {get;init;}
    public Dictionary<string,long>? DetectedByRoute {get;init;}
    public SessionConditions Conditions {get;init;}=new();
    public long[] MinuteIncome {get;init;}=[];
    public long RecentBurstNs {get;init;}
    public long RecentNormalNs {get;init;}
    public string Specification {get;init;}="1.18";
    public int IncomeRevision {get;init;}
    public Dictionary<IncomeGroup,bool>? InitialIncomeSwitches {get;init;}
    public RewardSplit[]? RewardSplits {get;init;}
    public RewardQuality? RewardStatus {get;init;}
    public Receipt[]? Receipts {get;init;}
    public Dictionary<long,Adjustment>? Edits {get;init;}
    public Dictionary<long,long>? ManualOriginals {get;init;}
    public Dictionary<IncomeGroup,bool>? IncomeSwitches {get;init;}
    public long[]? SmallResidualMinutes {get;init;}
    public bool ExcludeStatistics {get;init;}
    public bool YellowCandidate {get;init;}
    public long DamagedLogLines {get;init;}
    public long MissingNs {get;init;}
    public long SessionExtra {get;init;}
    public long Elapsed=>End-Start;
    public long? Hourly=>HourlyRate.Rounded(Total.Farming,Elapsed);
    public long? CurrentIncome=>Current.HasValue?Array.Find(Bursts,b=>b.Id==Current)?.Amount.Farming:null;
}

public sealed class LiveSession(long start,long threshold,bool simplified=false,StartOptions? intro=null,bool incomeRules=false)
{
    public event Action<long,object>? Interrupted;
    public IncomeLedger Ledger {get;}=new(start,threshold);
    private readonly BoostMonitor boost=new(start);
    public SessionConditions Conditions {get;set;}=new();
    public void ConfigureBoost(bool master,bool meseta,bool rare)=>boost.Configure(master,meseta,rare);
    public Action<BoostEvent>? BoostDiagnostic {get;set;}
    public Func<long>? DetectionClock {get;set;}
    public void ObserveLog(long at,bool readable,bool damaged=false)=>Ledger.Pickups.Poll(at,readable,damaged);
    private readonly Guid id=Guid.NewGuid();
    private readonly IncomeTimeline timeline=new(start);
    private readonly EncoreContinuity continuity=new();
    private readonly BurstTracker tracker=new(simplified,intro);
    public bool CollectFrameDetails
    {
        get => tracker.CollectFrameDetails;
        init => tracker.CollectFrameDetails=value;
    }
    private readonly List<long> cuts=[];
    private readonly NoticeTimeline notices=new();
    private FlashGate flashGate=new();
    private FlashSupport flashSupport=new();

    // Effective observation for the latest accepted frame. The capture reader
    // has no timeline, so only the session can qualify a visible flash.
    private long? explicitLost;
    private long? possibleFixedAt;
    private int possibleFixedCount;
    public GaugeObservation LastGauge {get;private set;}

    private GaugeObservation QualifyFlash(long at,GaugeObservation o)
    {
        int state=o.Obscured ? 2 : o.Valid ? 1 : 0;
        bool paused=flashGate.Pause(at,state);
        bool corroborated=flashSupport.Corroborates(state,paused,tracker.YellowCandidate,
            o.Count,o.Rainbow,o.Yellow??0,o.Top);
        if(!o.Obscured) return o;
        if(corroborated) return o with { Valid=true, Obscured=false };
        if(paused && o.Count<83 && o.Rainbow>=20 && o.Bottom>=20)
            return o with { Valid=true };
        return default(GaugeObservation) with { Obscured=true, Valid=paused };
    }

    private readonly Dictionary<int,BurstRecord> bursts=[];
    public Action<string>? Diagnostic {get;set;}
    readonly Dictionary<int,(long End,string Reason)> lastLimit=[];
    private long revision;
    private long? last,end,prediction;
    private int? active;
    private bool valid;
    private long? missingSince;
    public IncomeAllocation Ranges(long until)=>timeline.Finish(until);
    private void Boundary(BurstBoundary b)
    {
        if(b.Kind=="BURST_START")
        {
            bursts[b.Id]=new(b.Id,b.At,null,b.Detail,null,null,NoticeAttributes.Unknown,default,0);active=b.Id;
        }
        else if(bursts.TryGetValue(b.Id,out var prev))
        {
            if(timeline.ContainsBurst(b.Id)) bursts[b.Id]=prev with {End=b.At,EndReason=b.Detail,Nominal=b.Duration>0?b.Duration:null};
            else bursts.Remove(b.Id);
            active=null;
        }
    }
    private void Link(IReadOnlyList<LinkedNotice> list)
    {
        foreach(var n in list) if(bursts.TryGetValue(n.BurstId,out var b))bursts[b.Id]=b with {Attributes=n.Attributes};
    }
    private long generation;
    private long? firstAtCut;
    public bool BeginGeneration(long at,long value){
        if(end.HasValue || at<start || at<last || value<=generation)return false;
        Disconnect(at);
        generation=value;firstAtCut=at;
        return true;
    }
    public BurstFrame? CapturedFrame(long at,long value,GaugeObservation o,NoticeObservation n){
        if(value<generation || end.HasValue || at<start || at<last)return null;
        if(value>generation){
            if(generation!=0){if(!BeginGeneration(at,value))return null;}
            else generation=value;
        }
        if(firstAtCut==at && last==at)last=null;
        firstAtCut=null;
        return Frame(at,o,n);
    }
    public BurstFrame? Frame(long at,GaugeObservation o,NoticeObservation n,bool captured=true)
    {
        if(end.HasValue||at<start||at<=last)return null;
        long? provisional=null;
        if(!captured && !o.Valid && !n.Valid) {
            explicitLost??=missingSince??at;
            possibleFixedAt=null; possibleFixedCount=0;
        } else if(explicitLost is long gap) {
            // Keep raw loss frames UNKNOWN. Only fresh, complete colour observations
            // immediately after an explicit read failure can seed a fixed-5 candidate.
            if(at-gap<2*EndRules.Second && at-last<600_000_000 && o.Obscured &&
               o.Count==83 && o.Rainbow<5) {
                possibleFixedAt??=at; possibleFixedCount++;
            } else {
                if(at-gap<2*EndRules.Second && at-last<600_000_000 && o.Valid &&
                   !o.Obscured && o.Count==83 && o.Rainbow<5 && possibleFixedCount>=2)
                    provisional=possibleFixedAt;
                explicitLost=possibleFixedAt=null; possibleFixedCount=0;
            }
        }
        LastGauge=o=QualifyFlash(at,o);
        if(captured)continuity.Capture(at,o.Valid);
        var before=tracker.CandidatesAt;
        if(Diagnostic!=null){
            if(last is long previous && at-previous>=2*EndRules.Second)Diagnostic($"capture_gap from={previous-start} until={at-start}");
            if(!o.Valid&&missingSince==null)Diagnostic($"unknown from={at-start}");
            if(o.Valid&&missingSince!=null)Diagnostic($"recover at={at-start}");
        }
        if(at-last>=2*EndRules.Second || at-missingSince>=2*EndRules.Second){
            Link(notices.Interrupt(at,true));missingSince=null;
        }
        var empty=tracker.EmptyAt;
        if(o.Valid)missingSince=null;else missingSince??=at;
        last=at;valid=o.Valid;var v=tracker.Step(at,o,provisional);prediction=v.PredictedEnd;
        if(Diagnostic!=null && before!=tracker.CandidatesAt){
            var after=tracker.CandidatesAt;
            var outcome=v.Events.Any(x=>x.Kind=="BURST_START")?"confirmed":"cancelled";
            void Transition(string label,long? a,long? b){
                if(a==b)return;
                if(a.HasValue)Diagnostic($"{label} {outcome} first={a-start} at={at-start}");
                if(b.HasValue)Diagnostic($"{label} candidate first={b-start} at={at-start}");
            }
            Transition("yellow",before.Yellow,after.Yellow);
            Transition("rainbow",before.Rainbow,after.Rainbow);
            Transition("relight",before.Refill,after.Refill);
        }
        if(empty!=tracker.EmptyAt){
            if(tracker.EmptyAt is long first)Diagnostic?.Invoke($"end_candidate first={first-start}");
            else Diagnostic?.Invoke($"end_candidate {(v.Events.Any(x=>x.Kind=="BURST_END")?"confirmed":"cancelled")} at={at-start}");
        }
        foreach(var b in v.Events)Diagnostic?.Invoke($"boundary b={b.Id} kind={b.Kind} at={b.At-start} confirmed={at-start} reason={b.Detail}");
        timeline.Frame(at,v);
        foreach(var e in v.Events){if(e.Detail.StartsWith("fill_discontinuity_",StringComparison.Ordinal))continuity.Break(e.At);
            Boundary(e);
            if(e.Kind=="BURST_END"&&!timeline.ContainsBurst(e.Id))notices.Withdraw(e.Id,at);
            else notices.AddBoundary(e);}
        if(active is int id && v.Id==id && v.Duration>0 && bursts[id].Nominal!=v.Duration)
            bursts[id]=bursts[id] with {Nominal=v.Duration};
        var links=notices.Step(at,n);Link(links);v.Notifications=links;
        return v;
    }
    private void Interrupt(long at,string why)
    {
        explicitLost=possibleFixedAt=null; possibleFixedCount=0;
        flashGate=new();
        flashSupport=new();
        LastGauge=default;
        Diagnostic?.Invoke($"interrupt at={at-start} reason={why}");
        var before=tracker.Inspect(at,default);int? oldId=active;var links=notices.Interrupt(at,true);Link(links);
        var boundaries=tracker.Interrupt(at,why);foreach(var e in boundaries){timeline.Boundary(e);Boundary(e);}
        prediction=null;valid=false;Interrupted?.Invoke(at,new {type="interrupt_decision",at,why,oldId,newId=active,before,after=tracker.Inspect(at,default),boundaries,links});
    }
    public void Disconnect(long at)
    {
        if(end.HasValue)return;
        firstAtCut=null;missingSince=null;cuts.Add(at);Ledger.Pickups.Movement(at);continuity.Break(at);Interrupt(at,"disconnected_incomplete");timeline.Frame(at,new BurstFrame{State="UNKNOWN"});last=at;
    }
    public void Stop(long at){if(end.HasValue)return;Interrupt(at,"session_end_incomplete");end=at;}
    public Checkpoint Snapshot(long now,string status,long errors=0,long resets=0,bool corrected=false,Action<Checkpoint>? visualComparison=null)
    {
        long until=end??now;
        var rawRanges=timeline.Finish(until);
        var ranges=rawRanges;
        long missingNs=ranges.Intervals.Where(x=>x.Id==-1).Sum(x=>x.Until-x.From);
        if(incomeRules)ranges=ranges.BridgeRecoveredGaps();
        long version=++revision;
        var observed=bursts.Values.OrderBy(b=>b.Id).ToArray();
        if(visualComparison!=null)visualComparison(Build(ranges,observed,false));
        var result=Build(ranges,observed,corrected);
        return incomeRules?boost.Evaluate(result,Ledger.Pickups,rawRanges,DetectionClock?.Invoke()??now,BoostDiagnostic):result;

        Checkpoint Build(IncomeAllocation ranges,BurstRecord[] current,bool corrected){
        int? displayActive=active;long? displayedEnd=prediction;
        if(corrected){
            var limits=new Dictionary<int,long>();displayedEnd=null;
            for(int i=0;i<current.Length;i++){
                var b=current[i];
                int? cls=NominalDurationClassifier.Classify(b.Nominal);
                if(active==b.Id && cls>0 && !b.StartReason.StartsWith("partial")&&!b.StartReason.Contains("fixed5"))displayedEnd=b.Start+cls*EndRules.Second;
                if(b.End is long visual && EndRules.Predict("Auto",b,cls) is long predicted && !EndRules.Early(b,cls,10)){
                    long cap=until;
                    if(i+1<current.Length)cap=Math.Min(cap,Math.Max(visual,current[i+1].Start));
                    int cutIndex=cuts.BinarySearch(visual);
                    if(cutIndex<0)cutIndex=~cutIndex;
                    if(cutIndex<cuts.Count)cap=Math.Min(cap,cuts[cutIndex]);
                    bool bridge=incomeRules && cls>0 && !b.StartReason.StartsWith("partial") &&
                        Math.Abs(visual-b.Start-cls.Value*969_000_000L)<=3*EndRules.Second;
                    // Use observed gaps only. Withdrawn candidates also generate unknown
                    // intervals, but are never evidence of a recovery.
                    foreach(var r in ranges.Overlapping(visual,Math.Min(predicted,cap))){
                        if(r.Id!=-1)continue;
                        if(bridge && r.From>=visual && r.Until<=cap && timeline.Recovered(r))continue;
                        cap=Math.Max(visual,r.From);break;
                    }
                    limits[b.Id]=Math.Clamp(predicted,visual,Math.Max(visual,cap));
                    if(Diagnostic!=null && (!lastLimit.TryGetValue(b.Id,out var seen)||seen.End!=limits[b.Id]||end.HasValue)){
                        var next=current.Where(n=>n.Id!=b.Id&&n.Start>=visual).Select(n=>(long?)n.Start).Min();
                        var lost=ranges.Intervals.Where(r=>r.Id==-1&&r.Until>visual).Select(r=>(long?)Math.Max(visual,r.From)).Min();
                        var cut=cuts.Where(t=>t>=visual).Select(t=>(long?)t).Min();
                        var limit=limits[b.Id];
                        string reason=limit==predicted?"nominal":limit==next?"next":limit==cut?"disconnect":limit==lost?"unknown":end.HasValue?"stop":"observed";
                        lastLimit[b.Id]=(limit,reason);
                        Diagnostic($"cap b={b.Id} visual={visual-start} predicted={predicted-start} next={next-start} unknown={lost-start} cut={cut-start} until={until-start} result={limit-start} reason={reason}");
                    }
                    if(!end.HasValue && until>=visual && until<predicted && limits[b.Id]==until && valid){displayActive=b.Id;displayedEnd=predicted;}
                }
            }
            List<IncomeInterval> merged=[];
            void Add(IncomeInterval x){
                if(x.From>=x.Until)return;
                if(merged.Count>0 && merged[^1].Id==x.Id)merged[^1]=merged[^1] with {Until=x.Until};else merged.Add(x);
            }
            foreach(var range in ranges.Intervals){
                long from=range.From;
                if(range.Id is 0 or -1)foreach(var b in current.Where(b=>limits.ContainsKey(b.Id)&&b.End<range.Until&&limits[b.Id]>from)){
                    long a=Math.Max(from,b.End!.Value),z=Math.Min(range.Until,limits[b.Id]);if(z<=a)continue;
                    Add(range with {From=from,Until=a});Add(new(a,z,b.Id,"burst"));from=z;
                }
                Add(range with {From=from});
            }
            ranges=new(start,until,merged);
            current=current.Select(b=>limits.TryGetValue(b.Id,out var effective)?b with {End=effective}:b).ToArray();
        }
        const long minute=60*EndRules.Second;
        var minuteIncome=new long[checked((int)((until-start)/minute))+1];
        var residualMinutes=new long[minuteIncome.Length];
        long recentStart=Math.Max(start,until-60*minute),recentBurst=0,recentNormal=0;
        foreach(var r in ranges.Intervals){
            long ns=Math.Max(0,r.Until-Math.Max(r.From,recentStart));
            if(r.Id>0)recentBurst+=ns;
            if(r.Id==0)recentNormal+=ns;
        }
        int Owner(IncomeWindow w){int id=ranges.Locate(w).Id;return incomeRules&&id==-1?0:id;}
        Dictionary<int,Income> amounts=[];Dictionary<int,long> durations=[];Dictionary<int,long> kills=[];
        foreach(var (k,v) in Ledger.Bins)
        {
            int owner=Owner(k);if(owner>=-1)minuteIncome[Math.Clamp((k.Until-1-start)/minute,0,minuteIncome.Length-1)]+=v.Farming;
            if(owner>=-1)residualMinutes[Math.Clamp((k.Until-1-start)/minute,0,residualMinutes.Length-1)]+=v.Residual;
            amounts[owner]=amounts.GetValueOrDefault(owner)+v;
            if(incomeRules && owner>0 && v.Direct>0)
                kills[owner]=kills.GetValueOrDefault(owner)+Ledger.Pickups.Count(k);
        }
        foreach(var r in ranges.Intervals) durations[r.Id]=durations.GetValueOrDefault(r.Id)+(r.Until-r.From);
        long? Estimate(BurstRecord b)
        {
            if(!incomeRules)return null;
            long n=kills.GetValueOrDefault(b.Id);
            return n>0 || Ledger.Pickups.Observed(b.Start,b.End??until)?n:null;
        }
        var details=current.Select(b=>b with {EstimatedKills=Estimate(b),NominalClass=NominalDurationClassifier.Classify(b.Nominal),Amount=amounts.GetValueOrDefault(b.Id),KnownNs=durations.GetValueOrDefault(b.Id)}).ToArray();
        // Group decisions use the current set of confirmed notifications.
        continuity.Assign(details);
        var large=Ledger.Large.Select(v=>new Candidate(v.Window,v.Amount,Owner(v.Window))).ToArray();
        var burst=details.Aggregate(default(Income),(a,b)=>a+b.Amount);
        var normal=amounts.GetValueOrDefault(0);var unknown=amounts.GetValueOrDefault(-1);
        var total=burst+normal+unknown;
        Receipt[]? receipts=null;RewardSplit[]? splits=null;RewardQuality? quality=null;
        if(incomeRules)(receipts,splits,quality)=Ledger.Rewards.Project(Ledger.Receipts,Owner);
        if(receipts!=null)foreach(var r in receipts.Where(r=>r.Owner>=-1&&(r.Route is Route.Unclassified or Route.Reward))) residualMinutes[Math.Clamp((r.Window.Until-1-start)/minute,0,residualMinutes.Length-1)]-=r.Amount;
        return new(id,version,status,start,until,threshold,burst+normal+unknown,burst,normal,unknown,amounts.GetValueOrDefault(-2),amounts.GetValueOrDefault(-3),details.Sum(b=>b.KnownNs),durations.GetValueOrDefault(0)+(incomeRules?durations.GetValueOrDefault(-1):0),incomeRules?0:durations.GetValueOrDefault(-1),details,large,valid?displayActive:null,valid&&displayedEnd.HasValue?Math.Max(0,displayedEnd.Value-until):null,errors,resets){Conditions=Conditions,MissingNs=missingNs,YellowCandidate=!end.HasValue&&tracker.YellowCandidate,Specification=incomeRules?ProductVersion.Specification:"1.18",SmallResidualMinutes=incomeRules?residualMinutes:null,MinuteIncome=minuteIncome,RecentBurstNs=recentBurst,RecentNormalNs=incomeRules?until-recentStart-recentBurst:recentNormal,IncomeRevision=incomeRules?IncomeCorrections.CurrentRevision:0,InitialIncomeSwitches=incomeRules?IncomeCorrections.Defaults():null,RewardSplits=splits,RewardStatus=quality,Receipts=receipts,DetectedByRoute=receipts==null?null:IncomeCorrections.RouteTotals(total,receipts),VisualEnds=incomeRules?bursts.Values.Where(b=>b.End.HasValue).ToDictionary(b=>b.Id,b=>b.End!.Value):null};
        }
    }
}

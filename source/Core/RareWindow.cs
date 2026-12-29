using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
namespace Meseta.Measurement;

// All indices are local to one registration. [from,end) is reported as
// from+1 through end in diagnostics. Observation and processing clocks differ.
internal sealed class RareWindow(Action<BoostEvent> emit,decimal setting=130m,bool edited=false,string initialGroup="D2+40")
{
    const int Step=200, MaxBase=3000, MaxPost=1000, Capacity=19200;
    static readonly (int Width,int Up,int Down)[] Widths=[(400,50,70),(1200,40,45),(2400,34,34),(4800,28,28),(9600,23,23)];
    readonly record struct Sample(long At,PricePair Pair,bool High,int? Burst);
    readonly record struct Cells(int N,int High)
    {
        public bool Both=>High>0 && High<N;
        public static Cells operator +(Cells a,Cells b)=>new(a.N+b.N,a.High+b.High);
        public Cells Add(bool high)=>new(N+1,High+(high?1:0));
    }
    readonly record struct Counts(Cells Main,Cells B,Cells C)
    {
        public Cells All=>Main+B+C;
        public static Counts operator +(Counts a,Counts b)=>new(a.Main+b.Main,a.B+b.B,a.C+b.C);
    }
    sealed record Block(long From,long End,long First,long Last,int? Burst,Dictionary<PricePair,Cells> Groups)
    {
        public string Indices=>$"{From+1}-{End}";
        public int Count=>(int)(End-From);
    }
    readonly record struct Difference(decimal Base,decimal Post,decimal Delta,int Sign,double Z,int N0,int H0,int N1,int H1,string Hold)
    {
        public bool Valid=>Hold=="";
    }
    sealed class Boundary(long at,int net,string source)
    {
        public readonly long At=at;
        public int Net=net;
        public string Source=source;
        public Block? Basis;
        public int Sent;
    }

    // At most 96 complete bins. Ordinary scans use only the bin counts.
    // Retained positions support exact timestamps and off-grid schedule splits.
    readonly List<Sample> rows=new();
    readonly List<Counts> bins=new();
    readonly List<Boundary> boundaries=[];
    readonly Dictionary<long,Boundary> supports=[];
    // Per-boundary high water mark, including failed early comparisons.
    // Forget it once its prefix can no longer be evaluated.
    readonly Dictionary<long,(long Pivot,int Width)> evaluated=[];
    Counts partial;
    long epoch,offset,eligibleFrom,retired,lastAt=long.MinValue;
    int segment;
    bool normalEvidence,stable,watch,priorTarget;
    Boundary? removed;
    string group=initialGroup;
    (PricePair Main,PricePair B,PricePair C) cell=RareRules.Cell(initialGroup);
    public bool Warning {get;private set;}
    public bool Pending=>!Warning && watch;
    public int Direction {get;private set;}
    public long Total {get;private set;}
    public long Available=>Math.Max(0,Total-eligibleFrom);
    public int Warnings {get;private set;}
    public int Clears {get;private set;}
    public int Withdrawals {get;private set;}
    public bool Supported=>cell.Main!=default && setting>=100 && (setting<=350 || group.StartsWith("D2+",StringComparison.Ordinal) && setting<=380);
    public string Scope=>setting is <100 or >380?"outside_range":cell.Main==default?"unknown_group":!Supported?"outside_range":setting>350?"D2_extended":"calibrated_range";
    string State=>Warning?"warning":Pending?"monitoring":"normal";
    public void SetGroup(string name)
    {
        if(name==group)return;
        if(Total>epoch)Cut("group_change");
        group=name;cell=RareRules.Cell(name);
    }
    Sample At(long i)=>rows[(int)(i-offset)];
    Counts Sum(long from,long end)
    {
        Counts result=default;
        for(long i=from;i<end;){
            if((i-epoch)%Step==0 && i+Step<=end){
                result+=bins[(int)((i-offset)/Step)];
                i+=Step;
            }else{
                var r=At(i++);
                result=Include(result,r.Pair,r.High);
            }
        }
        return result;
    }
    Counts Include(Counts q,PricePair p,bool high)=>p==cell.Main?q with {Main=q.Main.Add(high)}:
        p==cell.B?q with {B=q.B.Add(high)}:q with {C=q.C.Add(high)};
    Block Slice(long from,long end)
    {
        var q=Sum(from,end);
        Dictionary<PricePair,Cells> groups=[];
        if(q.Main.N>0)groups.Add(cell.Main,q.Main);
        if(q.B.N>0)groups.Add(cell.B,q.B);
        if(q.C.N>0)groups.Add(cell.C,q.C);
        return new(from,end,At(from).At,At(end-1).At,At(end-1).Burst,groups);
    }
    static decimal Points(BigInteger numerator,BigInteger denominator)
    {
        // A large number of distinct groups can exceed the decimal range
        // before division. Keep the exact sign independently of presentation.
        if(denominator<=(BigInteger)(decimal.MaxValue/100m))return 100m*(decimal)numerator/(decimal)denominator;
        const decimal scale=1e24m;
        return (decimal)(100*numerator*(BigInteger)scale/denominator)/scale;
    }

    // Conditional score within each price pair. Changing the prevalence of enemy
    // types alone must not look like a change in rare-item probability.
    static Difference Contrast(Block basis,Block post,HashSet<PricePair>? eligible=null)
    {
        decimal weight=0,variance=0;
        // Sum (n0*h1 - n1*h0)/(n0+n1) and n0*n1/(n0+n1)
        // over the same pairs with one exact common denominator. Equal
        // proportions, including cancellation between pairs, have sign 0.
        BigInteger denominator=1,weightedBase=0,change=0,totalWeight=0;
        int n0=0,n1=0,h0=0,h1=0;
        bool oneSided=false,allHigh=true,allLow=true;
        foreach(var (pair,a) in basis.Groups){
            if(eligible!=null && !eligible.Contains(pair))continue;
            if(!post.Groups.TryGetValue(pair,out var b))continue;
            // A known denomination alone cannot establish that the extra
            // amount still exists. Other comparable populations remain usable.
            if(a.High==0 || b.High==0 || a.High==a.N || b.High==b.N){
                oneSided=true;
                allHigh&=a.High*100>=99*a.N && b.High*100>=99*b.N;
                allLow&=a.High==0 && b.High==0;
                continue;
            }
            int n=a.N+b.N;
            decimal p=(decimal)(a.High+b.High)/n;
            decimal w=(decimal)a.N*b.N/n;
            int factor=n/(int)BigInteger.GreatestCommonDivisor(denominator,n);
            denominator*=factor;
            var units=denominator/n;
            weightedBase=weightedBase*factor+units*(b.N*a.High);
            change=change*factor+units*(a.N*b.High-b.N*a.High);
            totalWeight=totalWeight*factor+units*(a.N*b.N);
            weight+=w;variance+=w*p*(1-p)*n/(n-1);
            n0+=a.N;n1+=b.N;h0+=a.High;h1+=b.High;
        }
        if(weight<=0)return new(0,0,0,0,0,0,0,0,0,!oneSided?"no_pair":allHigh?"saturated":allLow?"zero_variance":"one_sided");
        // Sparse overlap, identical all-high samples and zero variance do not clear an alarm.
        string hold=n0*2<basis.Count || n1*2<post.Count?"low_overlap":
            h0*100>=99*n0 && h1*100>=99*n1?"saturated":variance<=0?"zero_variance":"";
        decimal delta=Points(change,totalWeight);
        return new(Points(weightedBase,totalWeight),Points(weightedBase+change,totalWeight),delta,change.Sign,
            variance>0?(double)(delta*weight/100m)/Math.Sqrt((double)variance):0,n0,h0,n1,h1,hold);
    }
    static string Composition(Block a,Block b)=>string.Join(",",a.Groups.Keys.Union(b.Groups.Keys)
        .OrderBy(p=>p.Low).ThenBy(p=>p.High).Select(p=>{
            var left=a.Groups.GetValueOrDefault(p);var right=b.Groups.GetValueOrDefault(p);
            return $"{p.Low}/{p.High}={left.High}/{left.N}>{right.High}/{right.N}";
        }));

    readonly record struct Reading(long End,Counts Values,Cells Left,Cells Right,decimal D,decimal M,decimal A,decimal B,string Hold)
    {
        public int N=>Values.All.N;
        public long From=>End-N;
        public bool Valid=>Hold=="";
        public bool Pass(decimal t)=>Valid && RareRules.Pass(D,M,A,B,t);
    }
    Reading Read(long end,int n)
    {
        var l=Sum(end-n,end-n/2);var r=Sum(end-n/2,end);
        var value=l+r;var m=value.Main;var a=value.All;
        string hold=!Supported?Scope:RareRules.Gate(n,a.High,m.N,m.High)?"":m.N*2<n?"main_minority":
            100*a.High>=99*n || 100*m.High>=99*m.N?"saturated":"main_one_sided";
        decimal Delta(Cells c)=>c.N==0?0:RareRules.Delta(setting,c.N,c.High);
        return new(end,value,l.All,r.All,Delta(a),Delta(m),Delta(l.All),Delta(r.All),hold);
    }
    string Describe(Counts x)
    {
        var cells=new List<string>(3);
        void Put(PricePair p,Cells c){if(c.N!=0)cells.Add($"{p.Low}/{p.High}={c.High}/{c.N}");}
        Put(cell.Main,x.Main);Put(cell.B,x.B);Put(cell.C,x.C);
        return string.Join(",",cells);
    }
    void Log(string method,string reason,string before,Reading? sample=null,string? criteria=null,
             Boundary? plan=null,string? episode=null,decimal? last=null,Difference? diff=null,
             Difference? first=null,Difference? second=null,long? when=null)
    {
        var e=new BoostEvent(Guid.Empty,lastAt==long.MinValue?0:lastAt,0,"rare"){
            Target="rare",RegisteredRare=setting,ExpectedPercent=RareRules.Expected(setting),Scope=Scope,
            CurrentGroup=group,MainPair=cell.Main==default?null:$"{cell.Main.Low}/{cell.Main.High}",
            Method=method,Reason=reason,Before=before,After=State,Episode=episode,Source=plan?.Source??"registration",
            RareDelta=plan?.Net,PlanAt=plan?.At,ExpectedExpiry=plan?.At,ObservationAt=when??(lastAt==long.MinValue?null:lastAt),
            Criteria=criteria??RareRules.Criteria,Comparable=false,Attribute="normal",RecentDelta=last,
            Support=(priorTarget?"prior_target":"")+(normalEvidence?"ordinary":"")+string.Concat(supports.Keys.Order().Select(k=>"+"+k)),
            Evidence=$"segment={segment},valid={Total},available={Available},epoch={epoch},eligibleFrom={eligibleFrom},next={Total+Step-(Total-epoch)%Step},plans={boundaries.Count}",Basis="registered_conditions",
            Rare=Warning,RareWarnings=Warnings,RareClears=Clears,Withdrawals=Withdrawals,Pending=Pending,AcceptedRows=Total
        };
        if(sample is Reading t){
            var q=t.Values;var end=At(t.End-1);var start=At(t.From);
            decimal? previous=null;
            if(t.From-t.N>=offset){
                var prev=Sum(t.From-t.N,t.From);
                if(RareRules.Gate(t.N,prev.All.High,prev.Main.N,prev.Main.High) && t.Valid)
                    previous=100m*(q.All.High-prev.All.High)/(.197427m*t.N);
            }
            decimal estimate=setting+t.D;
            e=e with {Burst=end.Burst,Participation=end.Burst==null?"outside":"normal",
                Recent=$"{t.From+1}-{t.End}",FromRow=t.From+1,ToRow=t.End,TriggerAt=start.At,ObservationAt=end.At,
                Range=$"{start.At}..{end.At}",Count=t.N,High=q.All.High,Percent=100m*q.All.High/t.N,
                MainCount=q.Main.N,MainHigh=q.Main.High,LeftCount=t.Left.N,LeftHigh=t.Left.High,
                RightCount=t.Right.N,RightHigh=t.Right.High,MainDelta=q.Main.N==0?null:t.M,LeftDelta=t.A,RightDelta=t.B,
                SettingDelta=t.D,Estimate=estimate,EstimateScope=estimate is <100 or >350?"extrapolated":"within_range",
                PreviousDelta=previous,Direction=Math.Sign(t.D),Comparable=t.Valid,Units=Describe(q)};
            if(plan?.Basis is Block basis && diff is Difference v)
                e=e with {Basis=basis.Indices,Range=$"{basis.First}..{basis.Last}:"+e.Range,
                    BaselineCount=v.N0,BaselineHigh=v.H0,BaselinePercent=v.N0==0?null:v.Base,
                    DistributionDelta=v.Valid?v.Delta:null,Z=v.Valid?v.Z:null,
                    Comparable=t.Valid && v.Valid && first?.Valid==true && second?.Valid==true,
                    Units=Composition(basis,Slice(t.From,t.End)),
                    Evidence=e.Evidence+FormattableString.Invariant($",halves={first?.Delta:0.####}/{second?.Delta:0.####},overlap={v.N0}/{v.N1},half_overlap={first?.N0}/{first?.N1}+{second?.N0}/{second?.N1}")};
        }
        emit(e);
    }
    // A capture gap or movement advances the input watermark only. In
    // particular, never restart a partial bin or a scheduled prefix here.
    public void Retain(string reason,long at)=>Log("registered",reason,State,when:at,episode:"retained");
    public void Cut(string reason="cut")
    {
        var before=State;
        // A new actor may use the very same item on the very same second.
        // Do not let that actor revise evidence belonging to the prior one.
        if(reason=="target_changed"){
            priorTarget=Warning;normalEvidence=false;supports.Clear();removed=null;
        }
        epoch=offset=eligibleFrom=retired=Total;
        bins.Clear();rows.Clear();evaluated.Clear();partial=default;watch=false;stable=false;segment++;
        boundaries.RemoveAll(b=>reason=="target_changed" || b.At<=lastAt);
        Log("registered",reason,before);
    }
    public void Finish(long at)
    {
        Flush();
        if(Warning || Pending)Log("registered","unconfirmed_end",State,when:at,episode:Warning?"active_at_end":"watch_only");
        else if(!Supported || Available<400)Log("registered",!Supported?Scope:"under_400",State,when:at);
    }
    void Restart()
    {
        // The partially consumed bin belongs to neither the next alert nor
        // its recovery. Keep the positions for same-width diagnostics only.
        eligibleFrom=epoch+((Total-epoch+Step-1)/Step)*Step;
        watch=false;
    }
    void Clear(bool restored,Reading? match=null)
    {
        var before=State;
        var cancelled=removed;
        if(restored)Clears++;else Withdrawals++;
        Warning=false;priorTarget=normalEvidence=false;Direction=0;stable=restored;
        removed=null;supports.Clear();Restart();
        retired=Total;
        boundaries.RemoveAll(x=>x.At<=lastAt);
        if(restored)Log("recovery","restored",before,match,RecoveryRule(match!.Value.N),episode:"restored");
        else Log("scheduled","evidence_cancelled",before,plan:cancelled,episode:"withdrawal");
    }
    static string RecoveryRule(int n)=>n==2400?"N2400,abs=5/10/12":"N4800,abs=10/13/15";
    string Confirm(int direction,Boundary? plan)
    {
        if(plan==null)normalEvidence=true;else supports[plan.At]=plan;
        if(removed!=null)Log("scheduled","independent_support",State,plan:removed,episode:"plan_removed");
        removed=null;
        Direction=direction;
        if(Warning)return "additional";
        var label=Warnings>0?"recurrence":edited?"after_edit":stable?"new_mismatch":"initial_mismatch";
        Warning=true;Warnings++;Restart();
        return label;
    }
    // BoostMonitor batches schedule revisions until evidence at the same
    // evaluation can be merged. The one-shot interface also works without a poll.
    public void Schedule(long at,int net,string source){Revise(at,net,source);Flush();}
    internal void Revise(long at,int net,string source)
    {
        var existing=boundaries.Find(x=>x.At==at);
        if(existing?.Net==net)return;
        bool strong=Math.Abs((long)net)>=50;
        if(supports.TryGetValue(at,out var prior)){
            if(strong && Math.Sign(net)==Math.Sign(prior.Net)){
                prior.Net=net;prior.Source=source;return;
            }
            supports.Remove(at);
            if(priorTarget || normalEvidence || supports.Count>0)Log("scheduled","independent_support",State,plan:prior,episode:"plan_removed");
            else removed=prior;
        }
        if(existing!=null){
            if(strong && Math.Sign(net)==Math.Sign(existing.Net)){
                existing.Net=net;existing.Source=source;return;
            }
            boundaries.Remove(existing);
            Log("scheduled","offset_or_extended",State,plan:existing);
        }
        if(!strong){
            if(net!=0)Log("scheduled","net_below_50",State,plan:new(at,net,source));
            return;
        }
        var b=new Boundary(at,net,source);
        boundaries.Add(b);
        if(lastAt>=at)ProcessPlans();
    }
    internal void Flush()
    {
        if(removed!=null && Warning && !priorTarget && !normalEvidence && supports.Count==0)Clear(false);
    }
    bool ProcessPlans()
    {
        bool hit=false;
        for(int i=boundaries.Count-1;i>=0;i--){
            var b=boundaries[i];
            if(b.At>lastAt)continue;
            if(b.Basis==null){
                int index=rows.FindIndex(r=>r.At>=b.At);
                long split=offset+index;
                long start=Math.Max(Math.Max(retired,offset),split-MaxBase);
                if(index<0 || split-start<1000 || Total-split>MaxPost){
                    Log("scheduled","insufficient_basis",State,plan:b);
                    boundaries.RemoveAt(i);continue;
                }
                if(evaluated.TryGetValue(b.At,out var prior) && prior.Pivot==split){
                    b.Sent=prior.Width;
                    if(b.Sent>=MaxPost){boundaries.RemoveAt(i);continue;}
                }
                b.Basis=Slice(start,split);
            }
            var basis=b.Basis;
            while(b.Sent+Step<=Total-basis.End && b.Sent<MaxPost){
                int w=b.Sent+=Step;
                evaluated[b.At]=(basis.End,w);
                long begin=basis.End,mid=begin+w/2,end=begin+w;
                var t=Read(end,w);
                var all=Contrast(basis,Slice(begin,end));
                var left=Contrast(basis,Slice(begin,mid));var right=Contrast(basis,Slice(mid,end));
                bool ok=t.Valid && all.Valid && left.Valid && right.Valid &&
                    RareRules.Plan(b.Net,w,t.D,t.M,all.Delta,all.Z,left.Sign,right.Sign);
                string before=State;
                string? category=ok?Confirm(Math.Sign(b.Net),b):null;
                string why=ok?(category=="additional"?"additional":"confirmed"):
                    !t.Valid?t.Hold:!all.Valid?all.Hold:!left.Valid||!right.Valid?"half_unavailable":
                    left.Sign!=Math.Sign(b.Net)||right.Sign!=Math.Sign(b.Net)?"half_disagrees":"below_threshold";
                Log("scheduled",why,before,t,"pp>=5,absZ>=4.5,net>=50,D>="+(w==200?"60":"35")+",main>=75%,same_halves",
                    b,category,diff:all,first:left,second:right);
                if(ok){hit=true;break;}
            }
            if(b.Sent>=MaxPost || supports.ContainsKey(b.At))boundaries.RemoveAt(i);
        }
        return hit;
    }

    public void Add(long at,PricePair pair,bool high,int? burst)
    {
        if(at<lastAt || pair==default || cell.Main==default || pair!=cell.Main && pair!=cell.B && pair!=cell.C)return;
        lastAt=at;
        if(rows.Count>=Capacity){rows.RemoveRange(0,Step);bins.RemoveAt(0);offset+=Step;}
        rows.Add(new(at,pair,high,burst));Total++;
        partial=Include(partial,pair,high);
        bool tick=(Total-epoch)%Step==0;
        if(tick){
            bins.Add(partial);partial=default;
            if(evaluated.Count!=0)
                foreach(var entry in evaluated)
                    if(Total-entry.Value.Pivot>MaxPost)evaluated.Remove(entry.Key);
        }
        // Evaluate all evidence sharing this endpoint against the same
        // pre-transition range, including a scheduled onset right on a bin.
        long available=Available;
        bool timed=boundaries.Count>0 && ProcessPlans();
        if(!tick || available<400){
            if(tick && !timed)Log("registered",!Supported?Scope:"under_400",State);
            return;
        }
        Reading? best=null,match=null,monitor=null;
        string reason="below_threshold",criterion="";
        int sign=0;
        decimal? recent=null;
        foreach(var (width,up,down) in Widths){
            if(available<width)break;
            var q=Read(Total,width);
            int t=q.D>=0?up:down;
            if(width==1200 && q.Valid)recent=q.D;
            if(q.Valid && width is 2400 or 4800){
                if(match==null && RareRules.Restore(q.D,q.M,q.A,q.B,width))match=q;
                if(width==2400 && q.Pass(15))monitor=q;
            }
            bool pass=q.Pass(t);
            bool hasRecent=width<4800 || recent is decimal d && Math.Sign(q.D)*d>=10;
            if(best==null || q.Valid || !best.Value.Valid){
                best=q;criterion=$"N={width},T={t},up={up},down={down},main=75%,halves=10"+(width>=4800?",recent1200=10":"");
                reason=!q.Valid?q.Hold:!pass?"below_threshold":"recent_not_confirmed";
            }
            if(pass && hasRecent){sign=Math.Sign(q.D);break;}
        }
        string before=State;
        if(sign!=0){
            string label=Confirm(sign,null);
            Log("registered",label=="additional"?"additional":"confirmed",before,best,criterion,episode:label,last:recent);
            return;
        }
        if(timed)return;
        // A later endpoint in this same poll may independently support the
        // warning. Only the owner of the evaluation can finalize a withdrawal.
        if(removed!=null)return;
        if(match is Reading m){
            if(Warning)Clear(true,m);
            else{
                watch=false;stable=true;
                Log("recovery","consistent",before,m,RecoveryRule(m.N));
            }
            return;
        }
        watch=monitor!=null;
        if(monitor!=null && !Warning)
            Log("registered","watch",before,monitor,"N=2400,T=15,main=75%,halves=10",last:recent);
        else Log("registered",reason,before,best,criterion,last:recent);
    }
}

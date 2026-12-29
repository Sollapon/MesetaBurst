using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;

namespace Meseta.Measurement;

internal readonly record struct Share(int Id,long End,long Count,long High)
{
    public decimal Percent=>100m*High/Count;
}

internal sealed class RareChannel
{
    private readonly Queue<Share> baseline=[];
    private int direction,streak;
    public long LastChecked {get;private set;}
    public bool Warning {get;private set;}
    public bool Pending=>direction!=0 && !Warning;
    public string State=>Warning?"warning":Pending?"monitoring":"normal";
    public PricePair[] Pairs {get;set;}=[];
    public long BasisEnd=>baseline.Count>0?baseline.Last().End:0;
    public void Cut()=>streak=0;

    // Compare (p-current minus the arithmetic mean of three independent rates)
    // by cross products. No displayed percent or intermediate division is used
    // for the inclusive 2/3/4/8 point decisions.
    private readonly record struct Difference(BigInteger Value,BigInteger Scale)
    {
        public int Sign=>Value.Sign;
        public bool AtLeast(int points)=>BigInteger.Abs(Value)>=points*Scale;
        public bool AtMost(int points)=>BigInteger.Abs(Value)<=points*Scale;
        public static Difference From(Share current,IEnumerable<Share> basis)
        {
            BigInteger sum=0,denominator=1;
            foreach(var b in basis){
                sum=sum*b.Count+denominator*b.High;
                denominator*=b.Count;
            }
            return new(100*(3*denominator*current.High-sum*current.Count),3*denominator*current.Count);
        }
    }

    public BoostEvent Describe(BoostEvent e)=>e with {
        Before=State,After=State,Direction=direction==0?null:direction,Consecutive=streak,
        Basis=string.Join(",",baseline.Select(b=>b.Id)),
        BaselineCount=baseline.Count==0?null:baseline.Sum(b=>b.Count),
        BaselineHigh=baseline.Count==0?null:baseline.Sum(b=>b.High),
        BaselinePercent=baseline.Count==0?null:baseline.Average(b=>b.Percent)
    };

    public BoostEvent Check(BoostEvent e,Share s,EffectHint hint)
    {
        LastChecked=s.End;
        e=Describe(e) with {Comparable=true,Count=s.Count,High=s.High,Percent=s.Percent,
            RareDelta=hint.Change,Evidence=hint.Evidence,ExpectedExpiry=hint.Expires,UsedAt=hint.UsedAt};
        void Remember(){
            if(baseline.Count==3)baseline.Dequeue();
            baseline.Enqueue(s);
        }
        if(baseline.Count<3){
            // Even during warm-up a distribution shift of four points must
            // not join the two sides of a suspected change into one baseline.
            bool shifted=false;
            while(baseline.Any(b=>100*BigInteger.Abs((BigInteger)s.High*b.Count-(BigInteger)b.High*s.Count)
                                      >=4*(BigInteger)s.Count*b.Count)){
                baseline.Dequeue();
                shifted=true;
            }
            Remember();
            return e with {Reason=shifted?"unstable_basis":"insufficient_basis"};
        }
        var delta=Difference.From(s,baseline);
        e=e with {DistributionDelta=s.Percent-e.BaselinePercent};
        bool wasWatching=direction!=0;
        bool opposite=wasWatching && delta.Sign!=direction;
        bool known=hint.Change.HasValue;
        int points=hint.Change??0;
        bool eligible=Math.Abs(points)>=20;
        bool expedited=hint.Strong && Math.Abs(points)>=50 && Math.Sign(points)==delta.Sign;
        BoostEvent Result(string reason,int? required=null)=>e with {
            Direction=direction==0?e.Direction:direction,Reason=reason,After=State,Required=required,Consecutive=streak};
        if(wasWatching && delta.AtMost(2)){
            bool warned=Warning;
            Warning=false;direction=streak=0;
            Remember();
            return Result(warned?"restored":"monitor_cleared");
        }
        if(opposite){
            streak=0;
            if(Warning)return Result("opposite_without_restoration");
            direction=0;
        }
        if(direction==0){
            if((!known && delta.AtLeast(4)) || eligible){
                direction=eligible && !opposite?Math.Sign(points):delta.Sign;
                if(opposite && !delta.AtLeast(4) && Math.Sign(points)!=direction){
                    direction=0;
                    return Result("opposite_cancelled");
                }
                streak=0;
                return Result(opposite?"opposite_restart":"suspected",expedited?1:2);
            }
            if(!opposite)Remember();
            return Result(opposite?"opposite_cancelled":known?"below_20":"stable");
        }
        if(!delta.AtLeast(3)){
            streak=0;
            return Result("streak_reset",expedited?1:2);
        }
        if(Warning)return Result("warning_held");
        streak++;
        bool shortcut=expedited && delta.AtLeast(8);
        if(shortcut || streak>=2){
            Warning=true;
            return Result(shortcut?"confirmed_net_50":"confirmed_streak",shortcut?1:2);
        }
        return Result("support",2);
    }
}

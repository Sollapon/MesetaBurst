using System;
using System.Collections.Generic;
namespace Meseta.Measurement;
public sealed record SessionConditions(string Field="",int? Rank=null,decimal? Meseta=null,decimal? Rare=null,string Notes="",string Tags="");
public static class ProductMetrics
{
    public static double Duty(Checkpoint s)=>s.Elapsed<=0?0:Math.Clamp((double)s.BurstNs/s.Elapsed,0,1);
    public const long Minute=60_000_000_000;
    public static (double X,double Width) Bar(long start,long end,bool active,int? nominal,long known,long from,long span,double pixels,double dpi){
        if(end<=start || pixels<=0 || span<=0 || dpi<=0)return default;
        double duration=active?end-start:nominal is >0?nominal.Value*1e9:known;
        double interval=pixels*(end-start)/span;
        double width=Math.Min(interval,Math.Max(1/dpi,.85*pixels*duration/span));
        double center=pixels*((start-from)+(end-start)*.5)/span;
        double x=Math.Max(0,center-width/2),right=Math.Min(pixels,center+width/2);
        return(x,Math.Max(0,right-x));
    }
    public static IEnumerable<(long At,double Rate)> Trend(Checkpoint s,bool fullPeriod=false){
        var buckets=Array.ConvertAll(s.MinuteIncome,x=>(decimal)x);
        if(buckets.Length==0)yield break;
        if(!IncomeCorrections.SmallIncluded(s)){
            if(s.SmallResidualMinutes?.Length!=buckets.Length)yield break;
            for(int i=0;i<buckets.Length;i++)buckets[i]-=s.SmallResidualMinutes[i];
        }
        foreach(var row in IncomeCorrections.Lines(s)){
            var r=row.Raw;
            if(r.Owner < -1)continue;
            long basis=IncomeCorrections.Sale(r.Route)||r.Route==Route.Manual?0:r.Amount;
            long time=r.Route==Route.Manual?row.Edit.Created:r.Window.Until-1;
            int index=(int)Math.Clamp((time-s.Start)/Minute,0,buckets.Length-1);
            buckets[index]+=(decimal)row.Included-basis;
        }
        decimal total=0;
        for(int i=0;i<buckets.Length;i++){
            total+=buckets[i];
            if(i>0 && i*Minute==s.Elapsed && buckets[i]==0)break;
            long elapsed=Math.Min(s.Elapsed,(i+1)*Minute);
            if(elapsed>0 && (fullPeriod||elapsed>=s.Elapsed-60*Minute))yield return(s.Start+elapsed,HourlyRate.Raw(total,elapsed) is decimal rate?(double)rate:double.NaN);
        }
    }
}

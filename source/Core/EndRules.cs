using System;
using System.Linq;
using System.Collections.Generic;
namespace Meseta.Measurement;
public static class EndRules
{
    public const long Second=1_000_000_000;
    public static long? Predict(string mode,BurstRecord b,int? cls,double fraction=.031,double fallback=3){
        if(b.End is not long visual)return null;
        bool complete=!b.StartReason.StartsWith("partial")&&!b.StartReason.Contains("fixed5");
        if(mode=="Auto")mode=cls>0?(complete?"E4":"E3"):"E1";
        if(mode=="E0")return visual;
        if(b.EndReason?.StartsWith("visual_depleted")!=true||b.StartReason.Contains("fixed5"))return null;
        return mode switch{
          "E1"=>visual+(long)(fallback*Second),"E2" when cls>0=>visual+(long)(cls.Value*.03*Second),
          "E3" when cls>0=>visual+(long)(cls.Value*fraction*Second),"E4" when complete&&cls>0=>b.Start+cls.Value*Second,
          "fixed5s"=>visual+5*Second,"nominal5pct" when cls>0=>visual+(long)(cls.Value*.05*Second),_=>null};
    }
    public static long Cap(BurstRecord b,long visual,long end,IEnumerable<BurstRecord> bursts,IEnumerable<long> cuts,IncomeAllocation ranges)=>
        bursts.Where(x=>x.Id!=b.Id&&x.Start>=visual).Select(x=>x.Start).Concat(cuts.Where(t=>t>=visual))
        .Concat(ranges.Intervals.Where(x=>x.Id==-1&&x.Until>visual).Select(x=>Math.Max(visual,x.From))).Append(end).Min();
    public static bool Early(BurstRecord b,int? cls,double limit,double expected=.969)=>cls>0 && !b.StartReason.StartsWith("partial") &&
        b.End.HasValue && (b.End.Value-b.Start)/(double)Second < cls.Value*expected-limit;
}

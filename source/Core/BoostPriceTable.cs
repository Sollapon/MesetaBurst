using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Meseta.Measurement;

// The grid is immutable after type initialization. Keep the uncollapsed
// per-rate evidence for audit; match each distinct composition just once.
internal static class BoostPriceTable
{
    internal sealed record Row(string Site, decimal Rate, PricePair[] Pairs, string[] Origin);
    internal static readonly Row[] Rows=Generate().ToArray();

    private static IEnumerable<Row> Generate()
    {
        foreach(string site in new[]{"D1","D2","E5"})
        for(int i=0;i<=60;i++){
            int U(int b)=>b*(40+i)/40;
            int gap=U(30);
            PricePair P(int low)=>new(low,low+gap);
            PricePair[] pairs=site switch{
                "D1"=>[P(U(22)),P(U(20))],
                "D2"=>[P(U(28)),P(U(26)),P(U(25)+U(27))],
                _=>[P(U(25)),P(U(25)+U(26)+U(27)+U(28))]
            };
            bool measured=i is 16 or 20 || i==12 && site!="D1";
            var origin=Enumerable.Repeat(measured?"measured":"calculated",pairs.Length).ToArray();
            if(site=="D2" && i is 24 or 28)origin[2]="special_measured";
            if(site=="D2" && i==19)Array.Fill(origin,"auxiliary");
            yield return new(site,i*2.5m,pairs,origin);
        }
    }
    internal static string RateText(decimal rate)=>rate.ToString("0.#",CultureInfo.InvariantCulture);
}

internal sealed partial class BoostPrices
{
    // Auxiliary populations are site-specific group evidence. They are
    // deliberately absent from the generated pairs and the formal cells.
    private static PricePair[] Extras(string site,decimal rate)=>(site,rate) switch{
        ("D1",40)=>[new(168,210),new(170,212)],
        ("D1",50)=>[new(180,225),new(183,228)],
        ("D2",30)=>[new(163,202),new(166,205)],
        ("D2",40)=>[new(176,218),new(179,221)],
        ("D2",47.5m)=>[new(185,229),new(188,232)],
        ("D2",50)=>[new(189,234),new(192,237)],
        ("E5",30)=>[new(162,201)],
        ("E5",40)=>[new(175,217)],
        ("E5",50)=>[new(187,232)],
        _=>[]
    };

    private static Scale[] Build(string site)
    {
        List<Scale> scales=[];
        foreach(var row in BoostPriceTable.Rows.Where(x=>x.Site==site)){
            if(scales.Any(s=>s.Row!.Pairs.SequenceEqual(row.Pairs)))continue;
            var equivalent=BoostPriceTable.Rows.Where(x=>x.Site==site && x.Pairs.SequenceEqual(row.Pairs));
            var rates=equivalent.Select(x=>x.Rate).ToArray();
            bool measured=row.Origin[0]=="measured";
            var name=site+"+"+BoostPriceTable.RateText(row.Rate);
            scales.Add(new Scale(name,100+row.Rate,[..row.Pairs,..Extras(site,row.Rate)],
                knownThree:name=="D2+30",major:measured?(site=="D1"?4:3):0,
                primary:measured?row.Pairs.Length:0){Row=row,Rates=rates});
        }
        return scales.ToArray();
    }
    private static readonly Scale[] AllD1=Build("D1"),AllD2=Build("D2"),AllE5=Build("E5");
    private static readonly Scale[] Dext1=AllD1.Where(s=>!s.Calculated).ToArray();
    private static readonly Scale[] Dext2=AllD2.Where(s=>!s.Calculated).ToArray();
    private static readonly Scale[] Elnoza5=AllE5.Where(s=>!s.Calculated).ToArray();
    private static readonly Scale PartialParty=Dext2.Single(s=>s.Name=="D2+47.5");
    private Scale[] grid=[];

    internal string CurrentSource{
        get{
            if(!Known)return "unknown";
            var group=groups[Group];
            if(group.Row is not {} row)return "dynamic";
            if(!witnessed.TryGetValue(group,out var seen))return row.Origin[0];
            // A special pair does not turn the other roles into measurements.
            for(int k=0;k<row.Pairs.Length;k++){
                var pair=row.Pairs[k];
                if(seen.ContainsKey(pair.Low)||seen.ContainsKey(pair.High))return row.Origin[k];
            }
            return "auxiliary";
        }
    }
    internal string CandidateRates {
        get{
            if(!Known || groups[Group].Row==null)return "";
            var group=groups[Group];
            witnessed.TryGetValue(group,out var seen);
            return string.Join("/",grid.Where(s=>s.Spread==group.Spread &&
                (seen==null || seen.All(x=>x.Value<Repeated || s.Units.Contains(x.Key))))
                .SelectMany(s=>s.Rates).Select(BoostPriceTable.RateText));
        }
    }
}

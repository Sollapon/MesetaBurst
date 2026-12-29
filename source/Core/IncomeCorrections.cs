using System;
using System.Collections.Generic;
using System.Linq;
namespace Meseta.Measurement;

public enum Route { Unclassified, Pickup, PortSale, NpcSale, MarketProceeds, Manual, Legacy, Reward }
public enum IncomeGroup { Trial, AutoSale, Task, ItemSale, Reward }
public enum Inclusion { Excluded, SessionOnly, Original }
public sealed record Receipt(long Id,IncomeWindow Window,long Amount,Route Route,string? Event,int Owner=0);
public sealed record Adjustment(long Id,Inclusion State,long Amount,string Memo="",long Created=0);
public sealed record CorrectionLine(Receipt Raw,Adjustment Edit)
{
    public bool CanRestore=>Raw.Owner>=-1 && Raw.Route is Route.Unclassified or Route.Pickup or Route.Legacy;
    public long Included=>Edit.State==Inclusion.Excluded?0:Edit.Amount;
}
public static class IncomeCorrections
{
    public const int CurrentRevision=2;
    public const long MaxAmount=1_000_000_000_000_000;
    public static bool Sale(Route route)=>route is Route.PortSale or Route.NpcSale or Route.MarketProceeds;
    public static string Label(Route r)=>r switch {Route.Reward=>"リワード報酬",Route.Pickup=>"直接取得",Route.PortSale=>"アイテムポート手動売却",Route.NpcSale=>"NPCショップ売却",Route.MarketProceeds=>"マイショップ売上受取",Route.Manual=>"手動追加",Route.Legacy=>"旧記録（経路未記録）",_=>"未分類収入"};
    public static Route Classify(string? tag)=>tag switch {"[DiscradExchange]"=>Route.PortSale,"[Warehouse-Sell]"=>Route.NpcSale,"[TakeFromShop]"=>Route.MarketProceeds,"[Pickup]"=>Route.Pickup,_=>Route.Unclassified};
    public static Dictionary<string,long> RouteTotals(Income total,Receipt[] receipts){
        var sums=receipts.Where(r=>r.Owner>=-1 && Sale(r.Route)).GroupBy(r=>r.Route).ToDictionary(g=>Label(g.Key),g=>g.Sum(r=>r.Amount));
        long sales=sums.Values.Sum();
        long reward=receipts.Where(r=>r.Owner>=-1&&r.Route==Route.Reward).Sum(r=>r.Amount);
        sums["リワード報酬"]=reward;
        sums["直接取得"]=total.Direct;sums["未分類収入（残差）"]=total.Residual-reward;
        sums["その他の明示額（既存の別掲）"]=total.Other-sales;
        return sums;
    }
    public static Dictionary<IncomeGroup,bool> Defaults()=>new(){
        [IncomeGroup.Trial]=true,[IncomeGroup.AutoSale]=true,[IncomeGroup.Reward]=false,
        [IncomeGroup.Task]=false,[IncomeGroup.ItemSale]=false};
    public static object Groups(Checkpoint s){
        var items=(s.Receipts??[]).Where(x=>x.Owner>=-1).ToArray();
        object Row(IncomeGroup group,long? detected){
            bool initial=s.InitialIncomeSwitches?.GetValueOrDefault(group)??(group is IncomeGroup.AutoSale or IncomeGroup.Trial);
            return new {detected,enabled=s.IncomeSwitches?.GetValueOrDefault(group,initial)??initial};
        }
        return new {
            trial=Row(IncomeGroup.Trial,items.Where(x=>x.Route==Route.Pickup).Sum(x=>x.Amount)),
            autoSale=Row(IncomeGroup.AutoSale,SmallResidual(s)),
            reward=Row(IncomeGroup.Reward,items.Where(x=>x.Route==Route.Reward).Sum(x=>x.Amount)),
            unclassified=Row(IncomeGroup.Task,items.Where(x=>x.Route==Route.Unclassified).Sum(x=>x.Amount)),
            itemSale=Row(IncomeGroup.ItemSale,items.Where(x=>x.Route is Route.PortSale or Route.NpcSale).Sum(x=>x.Amount))
        };
    }
    public static decimal? WeightedHourly(IReadOnlyCollection<Checkpoint> rows){
        decimal elapsed=rows.Sum(r=>(decimal)r.Elapsed);
        return HourlyRate.Raw(rows.Sum(r=>(decimal)Project(r).Total.Farming),elapsed);
    }
    public static bool Eligible(Checkpoint s,BurstRecord b,int band){
        if(s.VisualEnds==null || !s.VisualEnds.TryGetValue(b.Id,out long end) || b.StartReason.StartsWith("partial") || b.StartReason.Contains("fixed5") || b.EndReason?.StartsWith("visual_depleted")!=true || b.NominalClass is not >0)return false;
        if(ProductVersion.RequiresCompleteTime(s.Specification) && (b.End is not long stop ||
           stop-b.Start<b.NominalClass.Value*EndRules.Second || b.KnownNs<stop-b.Start))return false;
        long expectedNs=b.NominalClass.Value*969_000_000L;
        return Math.Abs(end-b.Start-expectedNs)<=band*EndRules.Second;
    }
    public static IEnumerable<CorrectionLine> Lines(Checkpoint s){
        var edits=s.Edits??new Dictionary<long,Adjustment>();
        var receipts=s.Receipts??s.Candidates.Select((c,i)=>new Receipt(i+1,c.Window,c.Original,Route.Legacy,null,c.Allocation)).ToArray();
        foreach(var r in receipts){
            bool included=r.Owner>=-1 && (r.Route==Route.Legacy || (r.Route==Route.Pickup && s.IncomeRevision>=2));
            var def=new Adjustment(r.Id,included?Inclusion.Original:Inclusion.Excluded,r.Amount);
            var e=edits.GetValueOrDefault(r.Id,def);
            IncomeGroup? key=r.Route switch {Route.PortSale or Route.NpcSale=>IncomeGroup.ItemSale,Route.Pickup=>IncomeGroup.Trial,Route.Reward=>IncomeGroup.Reward,Route.Unclassified=>IncomeGroup.Task,_=>(IncomeGroup?)null};
            if(r.Owner>=-1 && key.HasValue && s.IncomeSwitches?.TryGetValue(key.Value,out bool on)==true)
                e=e with {State=!on?Inclusion.Excluded:key==IncomeGroup.Trial?Inclusion.Original:Inclusion.SessionOnly};
            yield return new(r,e);
        }
        foreach(var e in edits.Values.Where(x=>x.Id<0).OrderByDescending(x=>x.Id)){
            var raw=new Receipt(e.Id,new(e.Created,e.Created+1,IncomeSource.Explicit),s.ManualOriginals?.GetValueOrDefault(e.Id)??e.Amount,Route.Manual,null,0);
            yield return new(raw,e);
        }
    }
    public static Checkpoint Change(Checkpoint s,long[] ids,Inclusion? state,long? amount,string? memo,bool reset=false){
        var edits=new Dictionary<long,Adjustment>(s.Edits??new());
        var selected=Lines(s).Where(x=>ids.Contains(x.Raw.Id)).ToArray();
        if(selected.Length!=ids.Distinct().Count())throw new InvalidOperationException("対象の収入が見つかりません。");
        foreach(var row in selected){
            var r=row.Raw;
            if(reset){edits.Remove(r.Id);continue;}
            var e=row.Edit with {State=state??row.Edit.State,Amount=amount??row.Edit.Amount,Memo=memo??row.Edit.Memo};
            if(!Enum.IsDefined(e.State)||e.Amount<0||e.Amount>MaxAmount || (e.State==Inclusion.Original && !row.CanRestore) || (r.Owner < -1 && e.State!=Inclusion.Excluded))
                throw new InvalidOperationException("この経路・帰属先では指定の算入方法または金額を使用できません。");
            edits[r.Id]=e;
        }
        return s with {Edits=edits};
    }
    // Always start from the saved raw checkpoint. Projection is used for display/statistics only.
    // null distinguishes a checkpoint with no route-level evidence from an observed zero.
    public static long? SmallResidual(Checkpoint s,int? owner=null){
        if(s.Receipts==null)return null;
        long total=owner switch {null=>s.Total.Residual,0=>s.Normal.Residual,-1=>s.Unknown.Residual,_=>s.Bursts.FirstOrDefault(b=>b.Id==owner)?.Amount.Residual??0};
        return total-s.Receipts.Where(r=>r.Owner>=-1 && (owner==null || owner==r.Owner) && r.Route is Route.Unclassified or Route.Reward).Sum(r=>r.Amount);
    }
    public static long Excluded(Checkpoint s)=>Lines(s).Where(x=>x.Raw.Owner>=-1 && x.Raw.Route!=Route.MarketProceeds && x.Edit.State==Inclusion.Excluded).Sum(x=>x.Raw.Amount)+(SmallIncluded(s)?0:SmallResidual(s)??0);
    public static bool SmallIncluded(Checkpoint s)=>s.IncomeSwitches?.GetValueOrDefault(IncomeGroup.AutoSale,true)??true;
    public static Checkpoint Project(Checkpoint s){
        var delta=new Dictionary<int,long>();long extra=0;
        foreach(var row in Lines(s)){
            var r=row.Raw;if(r.Owner < -1)continue;
            long baseValue=Sale(r.Route)||r.Route==Route.Manual?0:r.Amount;
            long change=(row.Edit.State==Inclusion.Original?row.Included:0)-baseValue;
            delta[r.Owner]=checked(delta.GetValueOrDefault(r.Owner)+change);
            if(row.Edit.State==Inclusion.SessionOnly)extra=checked(extra+row.Included);
        }
        if(!SmallIncluded(s)){
            foreach(int owner in s.Bursts.Select(b=>b.Id).Append(0).Append(-1))
                delta[owner]=delta.GetValueOrDefault(owner)-(SmallResidual(s,owner)??0);
        }
        Income Adjust(Income income,long diff)=>income with {Correction=diff};
        var bursts=s.Bursts.Select(b=>b with {Amount=Adjust(b.Amount,delta.GetValueOrDefault(b.Id))}).ToArray();
        return s with {Bursts=bursts,Burst=Adjust(s.Burst,delta.Where(p=>p.Key>0).Sum(p=>p.Value)),Normal=Adjust(s.Normal,delta.GetValueOrDefault(0)),Unknown=Adjust(s.Unknown,delta.GetValueOrDefault(-1)),Total=Adjust(s.Total,checked(delta.Values.Sum()+extra)),SessionExtra=extra};
    }
}

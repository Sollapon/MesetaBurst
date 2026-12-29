using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace Meseta.Measurement;

// Only these two summaries leave the session. No actor, file identity or log sequence.
public sealed record RewardSplit(long Id,IncomeWindow Window,int Owner,long Original,long Reward,long Remainder,string State);
public sealed record RewardQuality(string Monitor,int Errors,int Invalid,int Unmatched,int Conflicts);

public sealed class RewardBook(long start,long threshold)
{
    public long StartTime=>start;
    private const long Second=1_000_000_000L;
    private sealed record Event(string File,long Seq,long Time,string Name,long Value);
    private sealed record SpanRow(string File,long Left,long Right,string Name,IncomeWindow Window,
        long Amount,long ReceiptId,long RewardId,bool Safe,long[] Occupied);
    private readonly List<SpanRow> windows=[];
    private readonly HashSet<Event> events=[];
    private readonly Dictionary<(string,long,long),(string Actor,long Value)> seen=[];
    private readonly Dictionary<string,(long Seq,long At,string Actor)> recent=[];
    // Unknown record between the last trustworthy order and the next one.
    private readonly Dictionary<string,(long Seq,long At)> openGap=[];
    private readonly List<(string File,long Left,long Right,long From,long Until)> holes=[];
    public int Lines, Accepted, Duplicates, Rejected, InvalidTimes;
    public Action<string>? Fault {get;set;}
    private void NextOrder(string key,long seq,long at){
        if(openGap.Remove(key,out var p)){
            holes.Add(seq>p.Seq && at>=p.At?(key,p.Seq,seq,p.At,at):
                (key,-1,long.MaxValue,Math.Min(at,p.At),Math.Max(at,p.At)));
            dirty=true;
        }
    }
    bool Affected(SpanRow w){
        if(openGap.TryGetValue(w.File,out var p) && w.Right>p.Seq && w.Window.Until>p.At)return true;
        foreach(var h in holes)
            if(w.File==h.File && w.Right>h.Left && w.Left<h.Right && w.Window.Until>h.From && w.Window.From<=h.Until &&
                Math.Max(w.Left,h.Left)<Math.Min(w.Right,h.Right)-1)return true;
        return false;
    }
    private readonly Dictionary<string,List<long>> resets=[];
    private readonly List<(SpanRow Row,long Sum,string State)> relevant=[];
    private long serial;
    private int invalid,conflicts,unmatched;
    private bool dirty;
    public string Monitor {get;set;}="waiting";
    public int Errors {get;set;}
    public void Invalidate(string file){
        openGap.TryAdd(file,recent.TryGetValue(file,out var p)?(p.Seq,p.At):(-1,start));dirty=true;
    }
    public void Damaged(string file){invalid++;Rejected++;Invalidate(file);Fault?.Invoke("reward_damage");}
    public void ResetAt(string file,long time){
        if(!resets.TryGetValue(file,out var list))resets[file]=list=[];
        list.Add(time);dirty=true;
    }
    public void Read(string file,string line,TimeZoneInfo zone){
        Lines++;
        var f=line.Split('\t');
        if(!LogTime.Try(f[0],zone,out var at,out var ambiguous)||ambiguous){
            InvalidTimes++;Damaged(file);Fault?.Invoke("reward_time");return;
        }
        if(at<start){Rejected++;return;}
        if(f.Length<4||f[3].Length==0||
           !long.TryParse(f[1],NumberStyles.None,CultureInfo.InvariantCulture,out long seq)){
            invalid++;Rejected++;ResetAt(file,at);return;
        }
        long n=0;
        if(f[2] is "\"32" or "32" && f.Length>=5 && f[4]=="N-Meseta"){
            string value=f.Length==6?f[5]:"";
            if(value.EndsWith('"'))value=value[..^1];
            if(!value.StartsWith("Num(",StringComparison.Ordinal)||!value.EndsWith(')')||
               !long.TryParse(value.AsSpan(4,value.Length-5),NumberStyles.None,CultureInfo.InvariantCulture,out n)||
               n is <=0 or >1_000_000_000_000_000){invalid++;Rejected++;ResetAt(file,at);return;}
        }
        if(seen.TryGetValue((file,seq,at),out var old)){
            Duplicates++;if(old!=(f[3],n))ResetAt(file,at);
            return;
        }
        NextOrder(file,seq,at);
        seen[(file,seq,at)]=(f[3],n);
        if(recent.TryGetValue(file,out var prior)){
            if(seq<=prior.Seq||at<prior.At)ResetAt(file,at);
        }
        recent[file]=(seq,at,f[3]);
        if(n==0){Rejected++;if(events.Count>0)dirty=true;return;}
        var item=new Event(file,seq,at,f[3],n);
        if(!events.Add(item))return;Accepted++;

        dirty=true;
    }

    // A receipt ID is stable across provisional, split and rolled-back projections.
    internal void Observe(string file,long left,long right,string name,IncomeWindow w,long amount,
                          long receipt,bool safe,List<long> occupied){
        if(amount<=0 || w.Until<=start)return;
        if(amount<threshold && (!safe||right-left<=1))return;
        var row=new SpanRow(file,left,right,name,w,amount,receipt,(1L<<50)+ ++serial,
            safe && w.From>=start && left>=0 && right>left && name.Length!=0,
            occupied.Count==0?Array.Empty<long>():occupied.ToArray());
        windows.Add(row);
        // Ordinary pickups never require a full scan on each screen refresh.
        if(amount>=threshold||events.Any(e=>Between(row,e)&&(e.Name==row.Name||InTime(row,e))))dirty=true;
    }
    // The shared sequence identifies the interval. Time validates a candidate
    // independently; an out-of-range sibling invalidates the entire split.
    static bool Between(SpanRow r,Event e)=>e.File==r.File&&e.Seq>r.Left&&e.Seq<r.Right;
    static bool InTime(SpanRow r,Event e)=>e.Time>=r.Window.From&&e.Time<=r.Window.Until-Second;
    static bool Inside(SpanRow r,Event e)=>Between(r,e)&&InTime(r,e);
    public string Explain(long id){
        var w=windows.Find(x=>x.ReceiptId==id||x.RewardId==id);
        if(w==null)return "no_window";
        if(!w.Safe)return "boundary_or_order";
        if(events.Any(e=>Between(w,e)&&w.Name==e.Name&&!InTime(w,e)))return "sequence_time_conflict";
        if(Affected(w))return "gap";
        if(resets.TryGetValue(w.File,out var marks)&&marks.Any(t=>t>=w.Window.From&&t<w.Window.Until))return "reset";
        var found=events.Where(e=>Inside(w,e)).ToList();
        if(found.Count==0)return events.Count==0?"not_received":"no_event_in_window";
        if(found.Any(e=>e.Name!=w.Name))return "actor";
        if(found.Any(e=>Array.IndexOf(w.Occupied,e.Seq)>=0))return "occupied";
        return found.Sum(e=>(decimal)e.Value)>w.Amount?"excess":"conflict";
    }
    void Resolve(){
        if(!dirty)return;
        dirty=false;relevant.Clear();conflicts=0;unmatched=events.Count;
        var totals=new Dictionary<long,long>();var blocked=new HashSet<long>();
        var timeConflicts=new HashSet<long>();
        foreach(var e in events){
            SpanRow? hit=null;
            foreach(var w in windows){
                if(!Between(w,e))continue;
                if(!InTime(w,e)){
                    if(e.Name==w.Name){
                        blocked.Add(w.RewardId);
                        timeConflicts.Add(w.RewardId);
                    }
                    continue;
                }
                if(hit!=null){blocked.Add(hit.RewardId);blocked.Add(w.RewardId);}
                hit=w;
            }
            if(hit==null)continue;
            if(hit.Name!=e.Name||Array.IndexOf(hit.Occupied,e.Seq)>=0||
                seen.Any(x=>x.Key.Item1==hit.File&&x.Key.Item2>hit.Left&&x.Key.Item2<hit.Right&&
                    x.Key.Item3>=hit.Window.From&&x.Key.Item3<hit.Window.Until&&x.Value.Actor!=hit.Name))blocked.Add(hit.RewardId);
            var before=totals.GetValueOrDefault(hit.RewardId);
            if(e.Value>hit.Amount-before)blocked.Add(hit.RewardId);
            else totals[hit.RewardId]=before+e.Value;
        }
        foreach(var w in windows){
            long sum=totals.GetValueOrDefault(w.RewardId);
            bool bad=!w.Safe||blocked.Contains(w.RewardId)||Affected(w)||
                resets.TryGetValue(w.File,out var cuts)&&cuts.Any(t=>t>=w.Window.From&&t<w.Window.Until);
            if(bad){if(sum!=0||blocked.Contains(w.RewardId)||w.ReceiptId!=0)conflicts++;sum=0;}
            if(sum>0)unmatched-=events.Count(e=>Inside(w,e));
            if(w.ReceiptId!=0||sum>0||blocked.Contains(w.RewardId))
                relevant.Add((w,sum,timeConflicts.Contains(w.RewardId)?"sequence_time_conflict":
                    bad?"uncertain":sum>0?"matched":"unmatched"));
        }
    }
    internal (Receipt[] Rows,RewardSplit[] Splits,RewardQuality Quality) Project(
        List<Receipt> input,Func<IncomeWindow,int> owner){
        Resolve();
        List<RewardSplit> splits=[];
        Dictionary<long,long> subtract=[];
        List<Receipt> rows=[];
        int edge=0;
        foreach(var (w,sum,state) in relevant){
            int id=owner(w.Window);
            long q=id>=-1?sum:0;
            if(id< -1 && sum>0)edge++;
            if(q>0){
                rows.Add(new(w.RewardId,w.Window,q,Route.Reward,null,id));
                if(w.ReceiptId!=0)subtract[w.ReceiptId]=q;
            }
            splits.Add(new(w.ReceiptId!=0?w.ReceiptId:w.RewardId,w.Window,id,w.Amount,q,w.Amount-q,id< -1?"edge":state));
        }
        foreach(var r in input){
            long rest=r.Amount-subtract.GetValueOrDefault(r.Id);
            if(r.Route==Route.Unclassified&&rest<threshold)continue;
            rows.Add(r with {Owner=owner(r.Window),Amount=rest});
        }
        return (rows.ToArray(),splits.ToArray(),new(Monitor,Errors,invalid,unmatched,conflicts+edge));
    }
}

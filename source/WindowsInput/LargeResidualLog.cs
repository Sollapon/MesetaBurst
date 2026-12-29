using Meseta.Storage;
using System.IO;
using System.Globalization;
using System.Text;
using System.Threading.Channels;
using Meseta.Measurement;

namespace Meseta.WindowsInput;

// A failure in this optional sink must not escape to the polling or SQLite worker.
internal sealed class LargeResidualLog : IDisposable
{
    const string Header="event_time\tsession_id\treceipt_id\tresidual\tbalance_before\tbalance_after\tsigned_explicit\tfrom_inclusive\tuntil_exclusive\tactionlog\tline_from\tline_to\tarea\trank\tregistered_meseta_pct\tregistered_rare_pct\tburst_id\tattribution";
    readonly record struct Entry(Guid Session,SessionConditions Conditions,string File,Lazy<long?> Prefix,ResidualEvidence Evidence,int? Burst,string Attribution,RewardSplit? Match=null);
    readonly Dictionary<long,RewardSplit> last=[];
    Guid previous;
    static readonly Lazy<long?> Empty=new(()=>null);
    internal void EnqueueMatches(Checkpoint s){
        if(previous!=s.Id){last.Clear();previous=s.Id;}
        foreach(var split in s.RewardSplits??[]){
            if(split.Original<1000 || last.GetValueOrDefault(split.Id)==split)continue;
            if(queue.Writer.TryWrite(new(s.Id,s.Conditions,"",Empty,default,null,"",split)))last[split.Id]=split;
            else Interlocked.Increment(ref failures);
        }
    }
    readonly Channel<Entry> queue=Channel.CreateBounded<Entry>(new BoundedChannelOptions(2048){SingleReader=true});
    readonly Task writer;
    readonly string folder;
    readonly TimeZoneInfo zone;
    readonly Func<DateTime> day;
    int failures;
    internal int Failures=>Volatile.Read(ref failures);
    internal LargeResidualLog(string folder,TimeZoneInfo zone,Func<DateTime>? today=null){
        this.folder=folder;this.zone=zone;day=today??(()=>TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow,zone).Date);
        writer=Task.Run(Drain);
    }
    internal void Enqueue(Checkpoint state,string name,Lazy<long?> prefix,ResidualEvidence e,long? stop){
        if(e.Amount<1000 || e.Window.Source!=IncomeSource.Residual)return;
        var w=e.Window;
        int? id=null;
        string owner="pending";
        if(stop.HasValue && w.From>=stop.Value)owner="outside_session";
        else if(w.From<state.Start || w.Until>stop)owner="session_edge";
        else {
            foreach(var b in state.Bursts){
                if(w.From>=(b.End??state.End)||w.Until<=b.Start)continue;
                if(w.From>=b.Start && w.Until<=(b.End??state.End)){
                    id=b.Id;owner="provisional_burst";
                }else owner="pending_boundary";
                break;
            }
            if(owner=="pending" && w.Until<=state.End)owner="provisional_normal";
        }
        if(!queue.Writer.TryWrite(new(state.Id,state.Conditions,Path.GetFileName(name),prefix,e,id,owner)))
            Interlocked.Increment(ref failures);
    }
    static string Escape(string? s)=>string.IsNullOrEmpty(s)?@"\N":s.Replace(@"\",@"\\").Replace("\t",@"\t").Replace("\r",@"\r").Replace("\n",@"\n");
    internal const string Daily="support.daily",Residual="support.residual",Match="support.reward",Boost="support.boost";
    static readonly (string Prefix,string Suffix,string Format,string Purpose)[] Files=[
        ("",".txt","yyyy-MM-dd",Daily),("large_residual_",".tsv","yyyyMMdd",Residual),
        ("reward_match_",".tsv","yyyyMMdd",Match),("boost_check_",".tsv","yyyyMMdd",Boost)
    ];
    internal static void Rotate(string dir,DateTime today){
        try{
            ManagedFiles.EnsureDirectory(dir);
            var oldest=today.Date.AddDays(-6);
            foreach(string file in ManagedFiles.ListFiles(dir)){
                try{
                    var name=Path.GetFileName(file);
                    foreach(var (prefix,suffix,format,purpose) in Files){
                        if(name.Length!=prefix.Length+format.Length+suffix.Length ||
                           !name.StartsWith(prefix,StringComparison.Ordinal)||!name.EndsWith(suffix,StringComparison.Ordinal))continue;
                        if(DateTime.TryParseExact(name.AsSpan(prefix.Length,format.Length),format,CultureInfo.InvariantCulture,DateTimeStyles.None,out var d)
                            && d<oldest)ManagedFiles.DeleteOwned(file,purpose);
                    }
                }catch(Exception){ /* A locked or unrelated file must not prevent other diagnostics. */ }
            }
        }catch(Exception){ }
    }
    DateTimeOffset Local(long ns)=>TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(ns/1_000_000_000),zone);
    static string Stamp(DateTimeOffset t)=>t.ToString("yyyy-MM-dd'T'HH:mm:sszzz",CultureInfo.InvariantCulture);
    static string Value(object? v)=>Convert.ToString(v,CultureInfo.InvariantCulture) is {Length:>0} s?s:@"\N";
    static readonly TsvBatch.Format ResidualFile=new("large_residual_",Residual,Header);
    static readonly TsvBatch.Format RewardFile=new("reward_match_",Match,
        "event_time\tsession_id\treceipt_id\tresidual\tstate\treward\tremainder\towner");

    string FormatLine(Entry row,DateTimeOffset timestamp){
        if(row.Match is {} m)
            return string.Join('\t',Stamp(timestamp),row.Session.ToString("D"),Value(m.Id),Value(m.Original),
                m.State,Value(m.Reward),Value(m.Remainder),Value(m.Owner));

        var e=row.Evidence;
        var c=row.Conditions;
        long? offset=row.Prefix.Value;
        return string.Join('\t',Stamp(timestamp),row.Session.ToString("D"),Value(e.ReceiptId>0?(long?)e.ReceiptId:null),
            Value(e.Amount),Value(e.Before),Value(e.After),Value(e.Signed),Stamp(Local(e.Window.From)),Stamp(Local(e.Window.Until)),
            Escape(row.File),Value(offset+e.FirstLine),Value(offset+e.LastLine),Escape(c.Field),Value(c.Rank),Value(c.Meseta),Value(c.Rare),Value(row.Burst),row.Attribution);
    }

    void Failed(Exception err,int count){
        Interlocked.Add(ref failures,count);
        System.Diagnostics.Trace.WriteLine($"{err.GetType().Name} 0x{err.HResult:X8}");
    }

    async Task Drain(){
        var batch=new TsvBatch(folder,Failed);
        while(await queue.Reader.WaitToReadAsync()){
            while(queue.Reader.TryRead(out var row)){
                try{
                    var today=day().Date;
                    var timestamp=Local((row.Match?.Window??row.Evidence.Window).Until-1_000_000_000);
                    if(timestamp.Date<today.AddDays(-6)){
                        batch.Flush();
                        Rotate(folder,today);
                        continue;
                    }
                    batch.Select(today,timestamp.Date,row.Session,row.Match==null?ResidualFile:RewardFile);
                    batch.Add(FormatLine(row,timestamp));
                }catch(Exception err){
                    batch.Flush();
                    Failed(err,1);
                }
            }
            batch.Flush();
        }
    }
    public void Dispose(){queue.Writer.TryComplete();writer.Wait(TimeSpan.FromSeconds(2));}
}

// Drain only rows already queued. Never wait to fill a batch or retry an
// uncertain write. Every commit uses the same ownership and schema checks.
internal sealed class TsvBatch(string folder,Action<Exception,int> failed)
{
    internal readonly record struct Format(string Prefix,string Purpose,string Header);
    const int Limit=16;
    readonly StringBuilder text=new();
    (DateTime Today,DateTime FileDay,Guid Session,Format Format) target;
    int rows;
    internal int Pending=>Volatile.Read(ref rows);

    internal void Select(DateTime today,DateTime fileDay,Guid session,Format format){
        var next=(today,fileDay,session,format);
        if(target==next)return;
        Flush();
        target=next;
    }

    internal void Add(string line){
        text.Append(line).Append('\n');
        if(++rows==Limit)Flush();
    }

    internal void Flush(){
        if(rows==0)return;
        try{
            LargeResidualLog.Rotate(folder,target.Today);
            var format=target.Format;
            string name=format.Prefix+target.FileDay.ToString("yyyyMMdd",CultureInfo.InvariantCulture)+".tsv";
            ManagedFiles.Append(Path.Combine(folder,name),format.Purpose,text.ToString(),format.Header+"\n");
        }catch(Exception ex){
            failed(ex,rows);
        }finally{
            rows=0;
            text.Clear();
        }
    }
}

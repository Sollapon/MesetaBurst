using System.IO;
using System.Threading.Channels;
using Meseta.Measurement;
using Meseta.WindowsInput;

namespace MesetaOverlayProbe;

// A full queue drops diagnostics only. Per-session counts include rejected enqueues.
internal sealed class BoostLog : IDisposable
{
    sealed class Count {internal long Write,Full,Header;}
    readonly Channel<(BoostEvent Row,Count Errors)> queue;
    readonly Task worker;
    readonly TsvBatch batch;
    readonly Func<DateTime> today;
    Count current=new(); // Producer counters for the latest session.
    Count owner=new();   // Consumer counters for the rows in flight.
    Guid session;
    int rejected,writes,incompatible;
    internal BoostLog(string folder,Func<DateTime>? day=null,int capacity=512){
        batch=new TsvBatch(folder,(ex,n)=>Failed(owner,ex,n));
        today=day??(()=>DateTime.Today);
        queue=Channel.CreateBounded<(BoostEvent,Count)>(new BoundedChannelOptions(capacity){SingleReader=true,SingleWriter=true});
        worker=Task.Run(Drain);
    }
    internal int WriteErrors=>Volatile.Read(ref writes);
    internal int Rejected=>Volatile.Read(ref rejected);
    internal int HeaderErrors=>Volatile.Read(ref incompatible);
    internal int Failures=>Rejected+WriteErrors;
    internal void Enqueue(BoostEvent row){
        if(row.Session!=session){current=new();session=row.Session;}
        if(!queue.Writer.TryWrite((row,current))){
            Interlocked.Increment(ref current.Full);
            Interlocked.Increment(ref rejected);
        }
    }
    static readonly TsvBatch.Format FileFormat=new("boost_check_",LargeResidualLog.Boost,BoostEvent.Header);

    void Failed(Count errors,Exception ex,int count){
        if(ex is InvalidDataException){
            errors.Header+=count;
            if(Interlocked.Add(ref incompatible,count)==count)
                SupportLog.Add("ブースト判定TSVの列が異なるため、旧原本を保持して当日分の追記を見送ります。");
        }
        errors.Write+=count;
        Interlocked.Add(ref writes,count);
    }

    async Task Drain(){
        while(await queue.Reader.WaitToReadAsync()){
            while(queue.Reader.TryRead(out var item)){
                var (row,errors)=item;
                try{
                    // Resolve the old session/day before reading this row's counters.
                    if(owner!=errors){batch.Flush();owner=errors;}
                    var day=today().Date;
                    batch.Select(day,day,row.Session,FileFormat);
                    batch.Add(row.ToTsv(errors.Write,Volatile.Read(ref errors.Full)));
                }catch(Exception ex){
                    batch.Flush();
                    Failed(errors,ex,1);
                }
                if(row.Event!="end")continue;
                batch.Flush();
                if(errors.Write>0 || Volatile.Read(ref errors.Full)>0 || row.TrialFailures>0 || row.DiagnosticFailures>0)
                    SupportLog.Add($"ブースト判定 書込失敗={errors.Write}（うち列違い={errors.Header}） 満杯={Volatile.Read(ref errors.Full)} 比較失敗={row.TrialFailures} 通知失敗={row.DiagnosticFailures}");
            }
            batch.Flush();
        }
    }
    public void Dispose(){
        queue.Writer.TryComplete();
        if(!worker.Wait(TimeSpan.FromSeconds(2)) || Failures>0)
            SupportLog.Add($"ブースト判定 累計欠落={Failures} 書込失敗={WriteErrors}（うち列違い={HeaderErrors}） 満杯={Rejected} 未処理={queue.Reader.Count+batch.Pending}");
    }
}

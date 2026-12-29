using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using Meseta.WindowsInput;

namespace MesetaOverlayProbe;

// The meter and the UI never synchronise with this reader. This object keeps
// only lifecycle state and a handful of anonymous timestamps, never filenames.
internal sealed class LogPrefetch
{
    const int Waiting=0,Queued=1,Running=2,Skipped=3,Stopping=4,Stopped=5,Completed=6,Failed=7;
    int state;
    readonly ConcurrentQueue<string> diagnostics=new();
    readonly string boot=Guid.NewGuid().ToString("N");
    long mainOrigin;
    static long Tick()=>Stopwatch.GetTimestamp();
    static string Ms(long ticks)=>(1000d*ticks/Stopwatch.Frequency).ToString("F3",CultureInfo.InvariantCulture);
    internal string Status=>Volatile.Read(ref state) switch{
        Waiting=>"waiting",Queued=>"queued",Running=>"running",Skipped=>"skipped",
        Stopping=>"cancel_requested",Stopped=>"cancelled",Completed=>"completed",_=>"failed"
    };
    internal string Request(int ordinal,int nextSession)=>
        $"boot={boot} request_no={ordinal} next_session={nextSession} prefetch={Status}";

    // Only the existing log owner drains these records. No diagnostic locks,
    // file writes or user callbacks are allowed on the prefetch thread.
    internal bool TryTake(out string? message)=>diagnostics.TryDequeue(out message);
    internal void Rendered(long builtMs,long mainTicks){
        long now=Tick();
        Volatile.Write(ref mainOrigin,now-mainTicks);
        string? build=typeof(LogPrefetch).Assembly.GetName().Version?.ToString(4);
        diagnostics.Enqueue($"起動　画面構築完了 {builtMs} ms ／ 初回描画 {mainTicks*1000/Stopwatch.Frequency} ms（Main開始から） build={build} boot={boot} stage=ui.first_render main_ms={Ms(mainTicks)}");
    }
    void Note(string step,string fields="",long? tick=null){
        long origin=Volatile.Read(ref mainOrigin);
        string since=origin==0?"":$" main_ms={Ms((tick??Tick())-origin)}";
        diagnostics.Enqueue($"prefetch boot={boot} stage={step}{since} {fields}".TrimEnd());
    }
    internal void Ready(long mainTicks){
        // Called from one idle-priority UI turn after ContentRendered.
        if(Interlocked.CompareExchange(ref state,Queued,Waiting)!=Waiting){
            if(Status=="skipped")Note("ui.ready",$"ready_ms={Ms(mainTicks)}");
            return;
        }
        Note("ui.ready",$"ready_ms={Ms(mainTicks)}");
        try{
            new Thread(Read){IsBackground=true,Name="MesetaBurst directory prefetch"}.Start();
        }catch(Exception){
            if(Interlocked.CompareExchange(ref state,Failed,Queued)==Queued)Note("failed","reason=schedule");
        }
    }
    internal void Cancel(string reason){
        while(true){
            int was=Volatile.Read(ref state);
            if(was is not (Waiting or Queued or Running))return;
            int next=was==Running?Stopping:Skipped;
            if(Interlocked.CompareExchange(ref state,next,was)!=was)continue;
            Note(next==Stopping?"cancel_requested":"skipped","reason="+reason);
            return;
        }
    }
    void Read(){
        long began=Tick();
        if(Interlocked.CompareExchange(ref state,Running,Queued)!=Queued)return;
        Note("begin",tick:began);
        int count=0;
        long enumerating=0;
        string? failure=null;
        try{
            if(Volatile.Read(ref state)==Running){
                var folder=ActionLogTail.DefaultFolder;
                if(!Path.IsPathFullyQualified(folder))failure="missing";
                else if(Volatile.Read(ref state)==Running){
                    enumerating=Tick();
                    using var files=Directory.EnumerateFiles(folder,"*.txt",SearchOption.TopDirectoryOnly).GetEnumerator();
                    while(Volatile.Read(ref state)==Running && files.MoveNext())count++;
                }
            }
        }catch(DirectoryNotFoundException){failure="missing";}
        catch(UnauthorizedAccessException){failure="denied";}
        catch(IOException){failure="io";}
        catch(Exception){failure="other";}
        long ended=Tick();
        int terminal=failure==null?Completed:Failed;
        if(Interlocked.CompareExchange(ref state,terminal,Running)==Stopping)
            Volatile.Write(ref state,Stopped);
        string detail=$"count={count} elapsed_ms={Ms(ended-began)} enum_ms={(enumerating==0?"NA":Ms(ended-enumerating))}";
        if(failure!=null)detail+=" reason="+failure;
        Note(Status,detail,ended);
    }
}

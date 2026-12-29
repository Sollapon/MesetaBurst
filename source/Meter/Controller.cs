using System.Collections.Concurrent;
using System.Diagnostics;
using System.IO;
using Meseta.Measurement;
using Meseta.Storage;
using Meseta.WindowsInput;
namespace MesetaOverlayProbe;

internal sealed record MeterView(Checkpoint? Session,string Connection,string Saving,string Log,bool Active,bool Draining,bool GameWindowShown,bool GameConnected,bool ScreenWarning,bool LogWarning,StartAudit? First=null,long Queued=0,long? StartCounter100ns=null);
internal sealed class Controller
{
    private readonly BlockingCollection<Action> queue=new();
    internal readonly LogPrefetch Prefetch=new();
    int requests,startedSessions;
    volatile bool firstRendered;
    internal void FirstRendered()=>firstRendered=true;
    private void DrainPrefetch(){
        while(Prefetch.TryTake(out var line))SupportLog.Add(line!);
    }
    private readonly Action<MeterView> render;
    private readonly Action<List<Checkpoint>> history;
    private readonly Action<string> error;
    private readonly TaskCompletionSource finished=new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task Finished=>finished.Task;
    // Consumed on the UI thread after Finished. Keep paths out of SupportLog.
    internal DatabasePriorException? StartupConflict { get; private set; }
    internal static string Folder=>MeterWindow.SampleFolder??PortablePaths.Data;
    private readonly LargeResidualLog residualLog=new(Path.Combine(Folder,"Support"),TimeZoneInfo.Local);
    private readonly Capture capture=new();
    private SessionStore db=null!;
    private LiveSession? session;
    private Checkpoint? snapshot;
    private ActionLogTail? log;
    private RewardTail? reward;
    readonly BoostLog boostLog=new(Path.Combine(Folder,"Support"));
    FinalSave finalSave=new();
    StartRequest? pending;
    volatile StartAudit? attempt;
    internal void CancelPendingStart()=>pending?.Cancel();
    internal bool RecoveryBlocked=>db?.RecoveryRequired==true;
    private RewardQuality? lastReward;
    private long? stop;
    private bool close,interrupted,retry,done;
    private long captureDue,logDue,renderDue,saveDue;
    private string saving="待機";
    private static readonly TimeProvider time=TimeProvider.System;
    private volatile SessionClock clock=SessionClock.Sample(time);
    private long Timestamp(long tick)=>clock.At(tick);
    private long Now()=>clock.At(SessionClock.Counter(time));
    // A dismissed conditions dialog never calls Start. Bind the UI owner at close admission.
    internal void BindExit(StartAudit? owner)=>attempt=owner;
    internal Controller(Action<MeterView> render,Action<List<Checkpoint>> history,Action<string> error)
    {
        this.render=render;this.history=history;this.error=error;
        var thread=new Thread(Run){IsBackground=true};thread.SetApartmentState(ApartmentState.MTA);thread.Start();
    }
    readonly SnapshotProjection display=new();
    private void Publish(StartAudit? first=null){
        var projected=display.Get(snapshot);
        render(new(projected,capture.State,saving,
        log==null?"待機":logWarning?$"読取エラー {log.IoErrors}件・破損行 {log.DamagedLines}件":log.HasReadableLog?"監視中":"ログ作成待ち",session!=null,stop.HasValue&&!retry,capture.GameWindowShown,capture.GameConnected,session!=null&&!capture.Recognized,session!=null&&logWarning,first,first?.Mark("ui.request")??0,
        session==null?null:clock.Counter100ns));
    }
    internal void WithStore(Action<SessionStore> work,bool idleOnly=false,bool refresh=true,Action? completed=null)=>queue.Add(()=>{
        try{
        if(RecoveryBlocked || finalSave.Body!=null)throw new InvalidOperationException("保存または復元が完了していません。");
        if(idleOnly&&!backupTask.IsCompleted)throw new InvalidOperationException("バックアップ実行中です。");
        if(idleOnly&&session!=null)throw new InvalidOperationException("計測中は実行できません。");
        work(db);if(refresh){var rows=db.History();
            if(session==null && snapshot!=null && !rows.Any(s=>s.Id==snapshot.Id))snapshot=null;
            history(rows);Publish();}
        }finally{completed?.Invoke();}
    });
    internal void Start(long threshold,SessionConditions conditions,Action completed,StartAudit? audit=null,
        bool notify=true,bool notifyMeseta=true,bool notifyRare=true){
        Prefetch.Cancel("measure");
        firstRendered=false;
        var a=audit??new StartAudit(false);attempt=a;
        var queued=a.Mark("request",Prefetch.Request(Interlocked.Increment(ref requests),Volatile.Read(ref startedSessions)+1));
        var request=new StartRequest();pending=request;
        queue.Add(()=>{
            var worker=a.Mark("worker.begin",since:queued);
            try{Begin(threshold,conditions,request,a,notify,notifyMeseta,notifyRare);}
            catch(Exception ex){a.Mark("start.failed",ex.GetType().Name,worker);throw new InvalidOperationException("計測開始に失敗しました。保存先と通常診断を確認してください。 ("+ex.GetType().Name+")",ex);}
            finally{a.Mark("worker.return",since:worker);completed();}
        });
    }
    void Begin(long threshold,SessionConditions conditions,StartRequest request,StartAudit a,
        bool notify,bool notifyMeseta,bool notifyRare){
        if(RecoveryBlocked || finalSave.Body!=null){a.Mark("blocked");return;}
        if(session!=null||close||!capture.GameConnected){a.Mark("unavailable");Publish();return;}
        var options=a.Mark("options.begin");
        var path=Path.Combine(PortablePaths.Root,"start-options.json");
        var intro=File.Exists(path)?System.Text.Json.JsonSerializer.Deserialize<StartOptions>(File.ReadAllText(path))??new():new StartOptions();
        if(intro.YellowRows is <1 or >83 || intro.HoldSeconds<=0)throw new InvalidDataException("開始条件が範囲外です。");
        a.Mark("options.end",since:options);
        var folder=a.Time("folder",()=>ActionLogTail.DefaultFolder);
        Dictionary<string,long>? Freeze(string name,Func<FreezeMetrics,Dictionary<string,long>?> captureLengths){
            var m=new FreezeMetrics();
            return a.Time(name,()=>captureLengths(m),_=>m.Describe());
        }
        var baseline=Freeze("action.freeze",m=>ActionLogTail.CaptureInitialLengths(folder,m));
        var initialRewards=Freeze("reward.freeze",m=>RewardTail.Freeze(folder,m));
        var origin=SessionClock.Sample(time);
        long start=origin.UtcNs;clock=origin;
        a.Mark("internal.start",$"utc_ns={start} counter_100ns={origin.Counter100ns}");
        captureDue=renderDue=start;
        capture.BeginSession(start);
        var initial=new List<BoostEvent>();
        var next=new LiveSession(start,threshold,true,intro,true){CollectFrameDetails=false,Conditions=conditions,BoostDiagnostic=initial.Add,DetectionClock=Now};
        next.ConfigureBoost(notify,notifyMeseta,notifyRare);
        next.ObserveLog(start,false);
        var tail=new ActionLogTail(folder,TimeZoneInfo.Local,next.Ledger,initialLengths:baseline);
        var s=next.Snapshot(start,"active",tail.IoErrors,tail.FileResets) with {Conditions=conditions};
        if(!request.Claim()){a.Mark("start.cancel");return;}
        a.Mark("claimed");
        saving="保存待ち";Publish();
        try{a.Time("sqlite",()=>{db.Save(s);return true;});}catch{saving="保存失敗";Publish();throw;}
        Interlocked.Increment(ref startedSessions);
        var setup=a.Mark("setup.begin");
        next.BoostDiagnostic=boostLog.Enqueue;
        foreach(var row in initial)boostLog.Enqueue(row);
        var faults=new HashSet<string>();
        void ReportFault(string kind){
            if(kind is "action_time" or "reward_time" or "reward_damage" && faults.Add(kind))
                SupportLog.Add("ログ行を隔離 "+kind);
        }
        tail.Trace=ReportFault;next.Ledger.Rewards.Fault=ReportFault;
        tail.ResidualFound=(name,prefix,e)=>{
            var context=snapshot?.Id==s.Id?snapshot:s;
            residualLog.Enqueue(context,name,prefix,e,stop);
        };
        lastReward=null;reward=new RewardTail(folder,TimeZoneInfo.Local,next.Ledger.Rewards,initialRewards);
        a.Mark("setup.end",since:setup);
        a.Time("reward.poll",()=>{reward.Poll(start);return next.Ledger.Rewards.Errors;},n=>$"opens={reward.Opens} errors={n}");
        a.Time("action.poll",()=>{tail.Poll();return tail.IoErrors;},n=>$"opens={tail.Opens} errors={n}");
        next.ObserveLog(Now(),tail.ReadableThisPoll,tail.IoErrors+tail.DamagedLines+tail.FileResets>0);
        logWarning=tail.IoErrors+tail.DamagedLines>0;snapshot=s;session=next;log=tail;lastErrors=lastResets=-1;stop=null;retry=false;saving="途中保存済";saveDue=start+5_000_000_000;logDue=start+500_000_000;Publish(a);
        if(PriorRareEnabled(conditions,notify,notifyRare))tail.BeginLookback();
    }
    // Only a session already eligible at Start may request historical uses.
    // The ordinary ActionLog/RewardLog cursors always run.
    static bool PriorRareEnabled(SessionConditions c,bool master,bool rare)=>
        master && rare && !string.IsNullOrWhiteSpace(c.Field) && c.Rank is >0 && c.Rare.HasValue;
    internal void Stop(bool exit)=>queue.Add(()=>{
        if(exit){StartAudit.Exit(attempt,"exit.worker");close=true;}
        if(finalSave.Body!=null){retry=false;saving="保存待ち";Publish();return;}
        if(session==null){done=close;return;}
        if(stop==null){stop=Now();session.Stop(stop.Value);interrupted=exit;}
        retry=false;Publish();
    });
    private Checkpoint KeepEdits(Checkpoint raw){
        residualLog.EnqueueMatches(raw);
        if(raw.RewardStatus is {} q && lastReward!=q){
            lastReward=q;
            SupportLog.Add($"RewardLog {q.Monitor} 読取異常 {q.Errors} 不正 {q.Invalid} 未照合 {q.Unmatched} 不確実 {q.Conflicts}");
        }
        return raw with {DamagedLogLines=log?.DamagedLines??0,IncomeSwitches=snapshot?.IncomeSwitches,Conditions=snapshot?.Conditions??new(),Edits=snapshot?.Edits,ManualOriginals=snapshot?.ManualOriginals};}
    static Checkpoint CommitLiveEdit(LiveSession live,Checkpoint fresh,Checkpoint changed,
        Action<Checkpoint> save,Action cancelLookback){
        var from=fresh.Conditions;
        var to=changed.Conditions;
        bool site=from.Field!=to.Field || from.Rank!=to.Rank;
        bool money=site || from.Meseta!=to.Meseta;
        bool stopRare=site || from.Rare.HasValue && from.Rare!=to.Rare;
        // Persist the withdrawal with the new inputs. History is independent.
        // A failed write must leave the running monitor and its prior read intact.
        if(money || stopRare)changed=changed with {
            MesetaWarning=!money && fresh.MesetaWarning,
            RareWarning=!stopRare && fresh.RareWarning
        };
        save(changed);
        live.Conditions=to;
        if(stopRare)cancelLookback();
        if(!money && from.Rare==to.Rare)return changed;
        // The first snapshot consumed observations up to the edit boundary with
        // the old inputs. Apply the edit before another Poll can enqueue rows.
        var current=live.Snapshot(fresh.End,"active",fresh.ReadErrors,fresh.Resets,true);
        return changed with {MesetaWarning=current.MesetaWarning,RareWarning=current.RareWarning,
            MesetaWarned=current.MesetaWarned,RareWarned=current.RareWarned};
    }
    internal void EditIncome(Guid id,Func<Checkpoint,Checkpoint> change)=>queue.Add(()=>{
        if(finalSave.Body!=null||stop!=null||RecoveryBlocked)throw new InvalidOperationException("停止・保存中は編集できません。");
        if(snapshot?.Id==id && session!=null){
            var fresh=KeepEdits(session.Snapshot(stop??Now(),"active",log!.IoErrors,log.FileResets,true));
            var changed=change(fresh);_=IncomeCorrections.Project(changed);
            snapshot=CommitLiveEdit(session,fresh,changed,db!.Save,log.EndLookback);
        }else{
            var changed=db!.EditSaved(id,change);if(snapshot?.Id==id)snapshot=changed;
        }
        history(db.History());Publish();
    });
    private Task backupTask=Task.CompletedTask;
    internal void BackupInBackground(Action<string> copy)=>queue.Add(()=>{
        if(close||RecoveryBlocked||finalSave.Body!=null)return;
        if(!backupTask.IsCompleted)throw new InvalidOperationException("バックアップ実行中です。");
        string dbPath=Path.Combine(Folder,"sessions.sqlite3");
        backupTask=Task.Run(()=>{try{copy(dbPath);}catch(Exception e){error(e.Message);}});
    });
    private DateTime lastRotation;
    private bool logWarning;
    private long lastErrors,lastResets,lastDamage;
    private void PollLog(){
        long before=log!.IoErrors+log.DamagedLines,bytes=log.NewBytes;var resets=log.FileResets;log.Poll();
        session!.ObserveLog(Now(),log.ReadableThisPoll,log.IoErrors+log.DamagedLines>before || log.FileResets!=resets);
        if(log.IoErrors+log.DamagedLines>before)logWarning=true;
        else if(log.NewBytes>bytes)logWarning=false;
        if(lastErrors!=log.IoErrors || lastResets!=log.FileResets || lastDamage!=log.DamagedLines){
            long at=Now();
            if(lastDamage!=log.DamagedLines && log.DamagedLines>0)SupportLog.Add($"ActionLog 破損行　累計 {log.DamagedLines}件");
            lastDamage=log.DamagedLines;lastErrors=log.IoErrors;lastResets=log.FileResets;
        }
    }
    private void Run()
    {
        try
        {
            if(SupportLog.Disabled){
                // Screenshot samples never open a real database or connect to the game.
                while(!done)queue.Take()();
                return;
            }
            var init=Stopwatch.StartNew();
            SupportLog.Rotate(lastRotation=DateTime.Today);
            using var store=new SessionStore(Path.Combine(Folder,"sessions.sqlite3"));db=store;
            long storeMs=init.ElapsedMilliseconds;
            var initialRows=db.History();
            SupportLog.Add($"起動　SQLite {storeMs} ms ／ 構造判定 ／ 履歴 {initialRows.Count}件 {init.ElapsedMilliseconds-storeMs} ms（計測スレッド）");
            history(initialRows);Publish();
            while(!done)
            {
                if(queue.TryTake(out var op,25))try{op();}catch(Exception e){StartAudit.Exit(attempt,"operation.exception."+e.GetType().Name);error(e.Message);}
                if(RecoveryBlocked){StartAudit.Exit(attempt,"thread.recovery_block");error("自動復旧できません。退避を保護して終了します。");break;}
                if(done)break;
                // At most one extra startup marker per idle turn. Do not insert
                // diagnostic writes into a request or wait for a pending read.
                if(op==null&&(session==null||firstRendered)&&queue.Count==0&&Prefetch.TryTake(out var marker))
                    SupportLog.Add(marker!);
                long now=Now();
                if(MeterWindow.SampleFolder==null&&now>=captureDue){captureDue=now+200_000_000;capture.Poll(now,stop==null?session:null,Timestamp);}
                if(session!=null&&finalSave.Body==null&&!retry)reward?.Poll(now);
                if(session!=null&&finalSave.Body==null&&!retry&&now>=logDue){logDue=now+500_000_000;PollLog();}
                if(session!=null && stop is long end && now-end>=3_000_000_000)
                {
                    if(retry)continue;

                    var body=finalSave.Seal(()=>{
                        PollLog();reward?.Poll(now,true);reward?.Dispose();reward=null;
                        log?.EndLookback();
                        var status=interrupted?"interrupted":"complete";
                        var fixedBody=KeepEdits(session.Snapshot(end,status,log!.IoErrors,log.FileResets,true));
                        _=IncomeCorrections.Project(fixedBody);
                        return fixedBody;
                    });
                    try{finalSave.Commit(db.SaveFinal);}
                    catch(Exception e){
                        snapshot=body;retry=true;close=false;saving="保存失敗・再試行待ち";SupportLog.Add("確定保存失敗・再試行待ち");
                        Publish();error("確定内容を保持しています。保存先を確認し「保存を再試行」を押してください。\n"+e.Message);continue;
                    }
                    finalSave=new();
                    snapshot=body;session=null;log=null;stop=null;saving="保存済み";history(db.History());Publish();done=close;continue;
                }
                if(MeterWindow.SampleFolder!=null)continue;
                if(now<renderDue)continue;
                renderDue=now+500_000_000;
                if(DateTime.Today!=lastRotation)SupportLog.Rotate(lastRotation=DateTime.Today);
                if(session!=null)
                {
                    snapshot=KeepEdits(session.Snapshot(stop??now,"active",log!.IoErrors,log.FileResets,true));
                    if(stop==null&&now>=saveDue)
                    {
                        saveDue=now+5_000_000_000;
                        try{db.Save(snapshot);saving="途中保存済";}catch(Exception e){saving="途中保存失敗 "+e.Message;}
                    }
                }
                Publish();
            }
        }
        catch (DatabasePriorException conflict) when (db == null)
        {
            StartupConflict = conflict;
            StartAudit.Exit(attempt, "thread.startup_conflict");
        }
        catch(Exception e){StartAudit.Exit(attempt,"thread.abnormal."+e.GetType().Name);error(e.Message);}
        finally{try{log?.EndLookback();Prefetch.Cancel("exit");DrainPrefetch();reward?.Dispose();boostLog.Dispose();residualLog.Dispose();backupTask.GetAwaiter().GetResult();capture.Dispose();
            if(done)StartAudit.Exit(attempt,"thread.normal");
        }catch(Exception e){StartAudit.Exit(attempt,"thread.cleanup_failed."+e.GetType().Name);}
        finally{finished.TrySetResult();}}
    }
}

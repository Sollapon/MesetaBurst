#nullable enable
using System;
using System.IO;
using System.Diagnostics;
using System.Threading;
using System.Threading.Tasks;
using System.Collections.Generic;
using System.Linq;
using System.Globalization;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;
using Microsoft.Win32.SafeHandles;
using Meseta.Measurement;

namespace Meseta.WindowsInput;
internal readonly record struct LogIdentity(uint Volume, ulong Index);
internal readonly record struct LogBoundary(LogIdentity? Id, long Length);
// A directory entry is a change detector only. Neither an offset nor an identity.
internal readonly record struct LogListing(long Length, long Modified)
{
    internal static LogListing From(FileInfo file)=>new(file.Length,file.LastWriteTimeUtc.Ticks);
}

internal sealed class FreezeMetrics
{
    internal string Enumeration="ok";
    internal int Listed,Targets,Success,Opened,Workers,Peak,Active,Scanned;
    internal long Longest,ListTicks,MaxStep,Filter,Wall,Open,Info,Close,Merge,Work,FileSum,Aggregation;
    internal bool Degraded;
    internal string Distribution="p50_ms=NA p95_ms=NA ge1=0 ge5=0 ge10=0 ge50=0 ge100=0";
    internal static string Ms(long ticks)=>(ticks*1000d/Stopwatch.Frequency).ToString("F5",System.Globalization.CultureInfo.InvariantCulture);
    internal void Enter(){
        int n=Interlocked.Increment(ref Active);
        int prior=Volatile.Read(ref Peak);
        while(prior<n && Interlocked.CompareExchange(ref Peak,n,prior)!=prior)prior=Volatile.Read(ref Peak);
    }
    internal void Summarize(long[] elapsed){
        if(elapsed.Length==0)return;
        Array.Sort(elapsed);
        int n=elapsed.Length;
        long middle=elapsed[n/2];
        if((n&1)==0)middle=elapsed[n/2-1]+(middle-elapsed[n/2-1])/2;
        long p95=elapsed[(int)Math.Ceiling(.95*n)-1];
        int AtLeast(int ms)=>elapsed.Count(x=>x*1000d>=ms*Stopwatch.Frequency);
        Distribution=$"p50_ms={Ms(middle)} p95_ms={Ms(p95)} ge1={AtLeast(1)} ge5={AtLeast(5)} ge10={AtLeast(10)} ge50={AtLeast(50)} ge100={AtLeast(100)}";
    }
    internal string Describe(){
        // Worker totals overlap. Only wall, list/filter, work and merge share the serial clock.
        return $"enum={Enumeration} targets={Targets} success={Success} failed={Targets-Success} max_ms={(Targets==0?"NA":Ms(Longest))} opened={Opened} scanned={Scanned} listed={Listed} selected={Targets} workers={Workers} peak={Peak} active_end={Active} fallback={(Degraded?1:0)} "+
            $"wall_ms={Ms(Wall)} list_ms={Ms(ListTicks)} list_max_ms={Ms(MaxStep)} filter_ms={Ms(Filter)} work_ms={Ms(Work)} merge_ms={Ms(Merge)} other_ms={Ms(Wall-ListTicks-Filter-Work-Merge)} "+
            $"open_ms={Ms(Open)} info_ms={Ms(Info)} close_ms={Ms(Close)} file_sum_ms={Ms(FileSum)} file_other_ms={Ms(FileSum-Open-Info-Close)} {Distribution} agg_ms={Ms(Aggregation)}";
    }
}
internal sealed class LogStart():Dictionary<string,long>(StringComparer.OrdinalIgnoreCase)
{
    internal readonly Dictionary<string,LogIdentity> Ids=new(StringComparer.OrdinalIgnoreCase);
    internal readonly HashSet<string> Failed=new(StringComparer.OrdinalIgnoreCase);
    internal readonly Dictionary<string,LogListing> Deferred=new(StringComparer.OrdinalIgnoreCase);
    sealed class Result(FileInfo file)
    {
        internal readonly FileInfo File=file;
        internal bool Opened,Success;
        internal LogBoundary Value;
        internal long Open,Info,Close,Elapsed;
    }
    static long Tick()=>Stopwatch.GetTimestamp();
    static void Inspect(Result row,FreezeMetrics? m)
    {
        m?.Enter();
        long begin=m==null?0:Tick(),stamp=begin;
        try{
            FileStream stream;
            try{
                stream=new FileStream(row.File.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                row.Opened=true;
            }finally{if(m!=null){stamp=Tick();row.Open=stamp-begin;}}
            try{
                row.Value=ActionLogTail.Boundary(stream);
            }finally{
                if(m!=null){long now=Tick();row.Info=now-stamp;stamp=now;}
                try{stream.Dispose();}finally{if(m!=null)row.Close=Tick()-stamp;}
            }
            row.Success=true;
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException or Win32Exception or OverflowException){
            row.Success=false;
        }finally{
            if(m!=null){row.Elapsed=Tick()-begin;Interlocked.Decrement(ref m.Active);}
        }
    }

    static void Run(List<Result> files,FreezeMetrics? metrics)
    {
        int count=files.Count;
        if(count==0)return;
        int next=-1;
        void Drain(){
            while(true){
                int index=Interlocked.Increment(ref next);
                if(index>=count)return;
                Inspect(files[index],metrics);
            }
        }
        // The controller is one participant. Do not queue a task for every historical file.
        var tasks=new List<Task>(3);
        try{
            for(int i=1;i<Math.Min(4,count);i++){
                try{
                    tasks.Add(Task.Factory.StartNew(Drain,CancellationToken.None,TaskCreationOptions.LongRunning,TaskScheduler.Default));
                }catch(Exception e)when(e is TaskSchedulerException or System.Threading.ThreadStateException or OutOfMemoryException){
                    if(metrics!=null)metrics.Degraded=true;
                    break; // All remaining indices are still owned by the workers and caller.
                }
            }
            if(metrics!=null)metrics.Workers=tasks.Count+1;
            Drain();
        }finally{
            // Join every started worker even when a worker threw. No continuation owns a file.
            if(tasks.Count>0)Task.WaitAll(tasks.ToArray());
        }
    }

    internal static LogStart? Capture(string folder,Regex pattern,FreezeMetrics? metrics=null)
    {
        var m=metrics;
        long start=Tick(),mark=start;
        var snapshot=new LogStart();
        var listed=new List<(FileInfo File,LogListing Hint)>();
        var today=DateTime.Today;
        string current=today.ToString("yyyyMMdd",CultureInfo.InvariantCulture);
        string previous=today.AddDays(-1).ToString("yyyyMMdd",CultureInfo.InvariantCulture);
        bool failed=false;
        try{
            IEnumerator<FileInfo>? e=null;
            try{
                try{e=new DirectoryInfo(folder).EnumerateFiles("*.txt").GetEnumerator();}
                finally{if(m!=null)m.ListTicks+=Tick()-mark;}
                while(true){
                    mark=Tick();FileInfo f;
                    try{if(!e.MoveNext())break;f=e.Current;}
                    finally{
                        if(m!=null){long step=Tick()-mark;m.ListTicks+=step;m.MaxStep=Math.Max(m.MaxStep,step);}
                    }
                    mark=Tick();
                    if(pattern.IsMatch(f.Name))listed.Add((f,LogListing.From(f)));
                    if(m!=null){m.Filter+=Tick()-mark;m.Scanned++;}
                }
            }finally{
                mark=Tick();
                try{e?.Dispose();}finally{if(m!=null)m.ListTicks+=Tick()-mark;}
            }
        }catch(DirectoryNotFoundException){if(m!=null)m.Enumeration="missing";}
        catch(Exception e)when(e is IOException or UnauthorizedAccessException){
            if(m!=null)m.Enumeration="failed";failed=true;
        }

        mark=Tick();
        // Rank the entire stream before adding the two dates. A date match in the top
        // three must not admit a fourth file. Merge and inspect in directory order.
        var newest=listed.OrderByDescending(x=>x.Hint.Modified)
            .ThenByDescending(x=>x.File.Name,StringComparer.OrdinalIgnoreCase)
            .Take(3).Select(x=>x.File).ToHashSet();
        List<Result> rows=[];
        foreach(var (file,hint) in listed){
            string name=file.Name;
            if(newest.Contains(file) || name.Length>=17 &&
                (name.AsSpan(9,8).SequenceEqual(current) || name.AsSpan(9,8).SequenceEqual(previous)))
                rows.Add(new(file));
            else snapshot.Deferred[name]=hint;
        }
        if(m!=null){m.Filter+=Tick()-mark;m.Listed=listed.Count;}
        mark=Tick();Run(rows,m);
        if(m!=null)m.Work=Tick()-mark;
        mark=Tick();
        foreach(var row in rows){
            string name=row.File.Name;
            if(!row.Success){snapshot.Failed.Add(name);continue;}
            if(row.Value.Id is LogIdentity id)snapshot.Ids[name]=id;
            snapshot[name]=row.Value.Length;
        }
        if(m!=null){
            m.Merge=Tick()-mark;
            m.Wall=Tick()-start;
            mark=Tick();
            m.Targets=rows.Count;
            foreach(var row in rows){
                if(row.Opened)m.Opened++;
                if(row.Success)m.Success++;
                m.Longest=Math.Max(m.Longest,row.Elapsed);
                m.Open+=row.Open;m.Info+=row.Info;m.Close+=row.Close;m.FileSum+=row.Elapsed;
            }
            try{m.Summarize(rows.Select(row=>row.Elapsed).ToArray());}
            catch(Exception){m.Distribution="p50_ms=NA p95_ms=NA ge1=NA ge5=NA ge10=NA ge50=NA ge100=NA";}
            m.Aggregation=Tick()-mark;
        }
        return failed?null:snapshot;
    }
    internal static string Key(string key,int epoch)=>epoch==0?key:key+"#"+epoch;

    // On first activity in a deferred path, locate the last complete pre-start
    // record on the opened generation. The directory length can be stale in
    // either direction, or point into a UTF-16 unit. Walk backwards in blocks,
    // inspecting only the time field, then replay the suffix in recording order.
    // A missing historical anchor permits explicit recovery, never a guessed delta.
    internal static (long Offset,bool Uncertain) Resume(FileStream file,byte[] buffer,
        LogListing hint,long length,long start,TimeZoneInfo zone)
    {
        if(length<2)return (0,hint.Length>2);
        if(file.ReadByte()!=255 || file.ReadByte()!=254)throw new IOException("Log encoding");
        long end=length&~1L, lineEnd=0;
        const int prefix=40; // 19 timestamp characters and a tab
        Span<byte> field=stackalloc byte[prefix];
        while(end>2){
            int count=(int)Math.Min(end-2,Math.Min(buffer.Length,65536));
            long from=end-count;
            file.Position=from;file.ReadExactly(buffer,0,count);
            for(int i=count-2;i>=(from==2?-2:0);i-=2){
                if(i>=0 && (buffer[i]!=10 || buffer[i+1]!=0))continue;
                long pos=from+i+2;
                if(lineEnd-pos>=prefix){
                    if(i+2+prefix<=count)buffer.AsSpan(i+2,prefix).CopyTo(field);
                    else{file.Position=pos;file.ReadExactly(field);}
                    if(field[38]==9 && field[39]==0 &&
                        LogTime.Try(System.Text.Encoding.Unicode.GetString(field[..38]),zone,out long at,out bool ambiguous) &&
                        !ambiguous && (at<start || at==start && pos<hint.Length)){
                        // A timestamp equal to the start cannot establish that a row
                        // already present (even partly) was written after the start.
                        // Preserve the normal partial-line barrier in both readers.
                        bool split=pos<hint.Length && hint.Length<lineEnd;
                        file.Position=0;
                        return (split?hint.Length:lineEnd,length<hint.Length);
                    }
                }
                lineEnd=pos;
            }
            end=from;
        }
        file.Position=0;
        return (2,hint.Length>2);
    }
}
internal sealed class ActionLogTail
{
    private const int Chunk = 1024 * 1024;
    private static readonly Regex Name = new(@"^ActionLog[0-9]{8}_[0-9]{2}\.txt$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    private readonly string folder;
    private readonly TimeZoneInfo zone;
    private readonly IncomeLedger ledger;
    private readonly Func<FileStream, LogIdentity>? identify;
    private readonly Dictionary<string, Entry> paths = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<LogIdentity, Cursor> cursors = [];
    private readonly byte[] buffer = new byte[Chunk];
    private bool initialized;
    // Only the active path verified on the preceding poll may span midnight.
    // This belongs to the session, never to the directory or the date.
    private Entry? monitored;
    private readonly IReadOnlyDictionary<string,long>? initialLengths;
    public bool HasReadableLog {get;private set;}
    // This observation is per tick. Cumulative I/O faults do not erase later coverage.
    internal bool ReadableThisPoll=>HasReadableLog;
    // Only the selected files have committed offsets. New paths start at the BOM.
    internal static Dictionary<string,long>? CaptureInitialLengths(string directory,FreezeMetrics? metrics=null)=>LogStart.Capture(directory,Name,metrics:metrics);
    internal Action<string>? Trace {get;set;}
    public int Opens {get;private set;}
    internal Action<string,Lazy<long?>,ResidualEvidence>? ResidualFound {get;set;}
    // The prefix is only needed for absolute line numbers, never for income.
    // Count once on the diagnostic worker, ensuring the same file is still openable.
    private long? CountPrefix(string path,LogIdentity id,long until){
        if(until<=2)return 0;
        try{
            using var input=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
            var info=ReadBoundary(input,identify);
            if(info.Id!=id || info.Size<until)return null;
            byte[] chunk=new byte[65536];long lines=0;input.Position=2;
            while(input.Position<until){
                int n=(int)Math.Min(until-input.Position,chunk.Length);input.ReadExactly(chunk,0,n);
                for(int i=0;i<n;i+=2)if(chunk[i]==10 && chunk[i+1]==0)lines++;
            }
            return lines;
        }catch(Exception){return null;}
    }
    public long NewBytes {get;private set;}
    public long DamagedLines {get;private set;}
    public long IoErrors { get; private set; }
    public long FileResets { get; private set; }
    public static string DefaultFolder => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments), "SEGA", "PHANTASYSTARONLINE2", "log_ngs");

    private sealed class Entry
    {
        public long SeenSize, InitialOffset, SeenMod, SeenOn;
        public Cursor? Current;
        public bool Watch, Recover, Present = true;
        public int Epoch;
        public LogIdentity? Identity;
        public LogListing? Deferred;
        public DateTime LastAppendDay;
        public bool Unread, UnreadChange;
        public long UnreadLength, UnreadFrom;
        public int UnreadEpoch;
        public bool Idle => !UnreadChange && Current is { Ready: true } reader &&
            reader.Offset == SeenSize && reader.Reader.AtLineBoundary && !reader.Reader.SessionActivity;

        public void MarkUnread(long start, long length, bool changed)
        {
            if (!Unread)
            {
                Unread = true;
                UnreadFrom = start;
                UnreadEpoch = Epoch;
            }
            UnreadChange |= changed;
            UnreadLength = Math.Max(UnreadLength, length);
        }

        public void ClearUnread(){
            Unread=UnreadChange=false;
            UnreadLength=0;
        }
    }

    private sealed class Cursor
    {
        public required ActionLogReader Reader;
        public long Offset, ReadOn;
        public bool Ready;
    }

    internal ActionLogTail(string folder, TimeZoneInfo zone, IncomeLedger ledger, Func<FileStream, LogIdentity>? identify = null, IReadOnlyDictionary<string,long>? initialLengths = null)
    {
        this.initialLengths=initialLengths;
        IoErrors=initialLengths==null?1:(initialLengths as LogStart)?.Failed.Count??0;
        this.folder = folder;
        this.zone = zone;
        this.ledger = ledger;
        this.identify = identify;
    }

    // One optional job after the first view has been published. This never runs
    // in the boot prefetch or in the freeze, and never borrows a live cursor.
    private readonly CancellationTokenSource endRead=new();
    private Task<PriorRareUses?>? read;
    private bool scheduled;
    internal void BeginLookback()
    {
        if(scheduled || initialLengths is not LogStart frozen)return;
        scheduled=true;
        var token=endRead.Token;
        try{
            read=Task.Run<PriorRareUses?>(()=>LoadPrior(frozen,token));
        }catch(Exception){ /* Distribution comparisons continue without an estimate. */ }
    }

    private PriorRareUses? LoadPrior(LogStart frozen,CancellationToken token)
    {
        try{
            var now=TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeMilliseconds(ledger.StartTime/1_000_000),zone);
            var today=now.ToString("yyyyMMdd",CultureInfo.InvariantCulture);
            // A logging process can keep yesterday's segment open past midnight.
            var previous=now.AddDays(-1).ToString("yyyyMMdd",CultureInfo.InvariantCulture);
            bool Candidate(string name)=>Name.IsMatch(name) &&
                (name.AsSpan(9,8).SequenceEqual(today)||name.AsSpan(9,8).SequenceEqual(previous));
            if(frozen.Failed.Any(Candidate))return null;
            var result=new PriorRareUses(ledger.StartTime,zone);
            foreach(var (name,length) in frozen){
                token.ThrowIfCancellationRequested();
                if(length<2 || !Candidate(name))continue;
                if(!frozen.Ids.TryGetValue(name,out var id))return null;
                using var file=new FileStream(Path.Combine(folder,name),FileMode.Open,FileAccess.Read,
                    FileShare.ReadWrite|FileShare.Delete);
                var boundary=ReadBoundary(file,identify);
                if(boundary.Id!=id||boundary.Size<length)return null;
                result.Read(file,length,token);
            }
            return result;
        }catch(Exception){return null;}
    }
    internal void EndLookback()
    {
        endRead.Cancel();
        read=null; // File and token released in the job. Never join an OS read.
    }
    private void ReceiveLookback()
    {
        if(read is not {IsCompleted:true} ready)return;
        read=null;
        if(ready.IsCompletedSuccessfully && ready.Result is {} result)result.Publish(ledger);
    }

    // Entry is a name. Cursor is the file being read. A changed name is
    // not enough evidence to discard a cursor that can still be in use.
    private long pollNumber;

    private sealed class Scan(long number, DateTime day, Entry? previous)
    {
        public readonly long Number = number;
        public readonly DateTime Day = day;
        public readonly Entry? Previous = previous;
        public Entry? Selected;
        public bool DailyPresent, FailedCandidate, DeniedCandidate, CaughtUp, IdleAbsent;
        public int IdleFaults;
        public long? ActiveFrom, LostFrom;
        public HashSet<LogIdentity>? Replaced;
        private bool continuing, received;

        public void Lost(Entry entry)
        {
            if (!entry.Unread) return;
            LostFrom = Math.Min(LostFrom ?? entry.UnreadFrom, entry.UnreadFrom);
            entry.ClearUnread();
        }

        public void Read(Entry entry, bool daily, bool appended, int previousEpoch)
        {
            if (entry == Previous && entry.Epoch == previousEpoch) continuing = true;
            if (!daily && entry.LastAppendDay != Day) return;
            if (Selected == null || (appended && !received)) Selected = entry;
            received |= appended;
        }

        // A quiet, readable log can span midnight. Do not mask failures of
        // today's log, or a new file that has not received its BOM yet.
        public Entry? Select() => Selected ??
            (continuing && !DailyPresent && !FailedCandidate ? Previous : null);
    }

    // Single worker. Final collection uses the same path as live playback.
    internal void Poll()
    {
        ReceiveLookback();
        var scan = new Scan(++pollNumber, TimeZoneInfo.ConvertTime(DateTimeOffset.UtcNow, zone).Date, monitored);
        monitored = null;
        HasReadableLog = false;
        FileInfo[] files;
        try
        {
            files = new DirectoryInfo(folder).EnumerateFiles()
                .Where(f => Name.IsMatch(f.Name))
                .OrderByDescending(f => f.LastWriteTimeUtc)
                .ThenByDescending(f => f.Name, StringComparer.OrdinalIgnoreCase).ToArray();
        }
        catch (DirectoryNotFoundException) { files = []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            IoErrors++;
            foreach (var cursor in cursors.Values) cursor.Reader.BreakBalance();
            return;
        }

        long errors = IoErrors, resets = FileResets, damage = DamagedLines;
        string Prefix(DateTime d) => "ActionLog" + d.ToString("yyyyMMdd", CultureInfo.InvariantCulture) + "_";
        string today = Prefix(scan.Day), yesterday = Prefix(scan.Day.AddDays(-1));
        for (int i = 0; i < files.Length; i++)
        {
            var file = files[i];
            bool daily = file.Name.StartsWith(today, StringComparison.OrdinalIgnoreCase);
            bool candidate = daily || file.Name.StartsWith(yesterday, StringComparison.OrdinalIgnoreCase);
            scan.DailyPresent |= daily;
            Visit(scan, file, daily, candidate, i < 2);
        }

        FinishListing(scan);
        monitored = scan.Select();
        HasReadableLog = monitored != null;
        bool idleOnly = (scan.IdleFaults > 0 || scan.IdleAbsent) &&
            IoErrors - errors == scan.IdleFaults && damage == DamagedLines && resets == FileResets;
        ledger.NoteCountAccess(scan.ActiveFrom.HasValue || scan.DeniedCandidate,
            scan.CaughtUp && !scan.LostFrom.HasValue, scan.ActiveFrom, scan.LostFrom, idleOnly);
        initialized = true;
    }

    private Entry FirstSeen(string name, LogListing listing, bool preferred, out bool changed)
    {
        var frozen = initialLengths as LogStart;
        bool recover = (initialLengths == null && !initialized) || frozen?.Failed.Contains(name) == true;
        LogListing? hint = frozen != null && frozen.Deferred.TryGetValue(name, out var h) ? h : null;
        long offset = initialLengths?.GetValueOrDefault(name) ?? 0;
        changed = initialized || (hint.HasValue ? hint.Value != listing : !recover && listing.Length != offset);
        return new Entry
        {
            Deferred = hint,
            Watch = recover || changed || (!hint.HasValue && preferred),
            InitialOffset = offset,
            Recover = recover,
            Identity = frozen != null && frozen.Ids.TryGetValue(name, out var id) ? id : null
        };
    }

    private void Visit(Scan scan, FileInfo file, bool daily, bool candidate, bool newest)
    {
        paths.TryGetValue(file.Name, out var entry);
        if (entry != null) entry.SeenOn = scan.Number;
        bool changed = false;
        try
        {
            var listing = LogListing.From(file);
            if (entry == null)
            {
                entry = FirstSeen(file.Name, listing, daily || newest, out changed);
                paths.Add(file.Name, entry);
                entry.SeenOn = scan.Number;
            }
            else if (!entry.Present || entry.SeenSize != listing.Length || entry.SeenMod != listing.Modified)
            {
                changed = entry.Watch = true;
            }

            if (listing.Length < entry.UnreadLength) scan.Lost(entry);
            entry.Present = true;
            entry.SeenSize = listing.Length;
            entry.SeenMod = listing.Modified;
            if (!entry.Watch) return;

            if (entry.Unread && changed) entry.UnreadChange = true;
            int epoch = entry.Epoch;
            bool appended = Inspect(file.FullName, entry, scan);
            if (appended) entry.LastAppendDay = scan.Day;
            if (entry.UnreadEpoch != entry.Epoch) scan.Lost(entry);
            if (entry.Current is { Ready: true } cursor)
            {
                cursor.ReadOn = scan.Number;
                scan.Read(entry, daily, appended, epoch);
                cursor.Reader.ReadThrough();
                CheckTail(scan, entry, cursor);
            }
            if (entry.Unread && candidate) scan.DeniedCandidate = true;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or Win32Exception or OverflowException)
        {
            IoErrors++;
            scan.DeniedCandidate |= candidate;
            scan.FailedCandidate |= candidate;
            if (entry == null) return;
            if (!changed && entry.Idle) scan.IdleFaults++;
            if (entry.UnreadEpoch != entry.Epoch) scan.Lost(entry);
            entry.MarkUnread(ledger.CountReadThrough, entry.SeenSize, changed || entry.LastAppendDay == scan.Day);
            entry.Current?.Reader.BreakBalance();
        }
    }

    private void CheckTail(Scan scan, Entry entry, Cursor cursor)
    {
        if (cursor.Reader.PendingAction)
            entry.MarkUnread(ledger.CountReadThrough, cursor.Offset, true);
        if (!entry.Unread) return;
        if (cursor.Offset < entry.UnreadLength) scan.Lost(entry);
        else if (cursor.Reader.AtLineBoundary)
        {
            scan.CaughtUp = true;
            entry.ClearUnread();
        }
    }

    // Resolve losses only after all names have been visited. A moved reader
    // keeps its position and sequence. A genuinely new file never inherits
    // the old balance. A truncation is handled immediately in Inspect.
    private void FinishListing(Scan scan)
    {
        Dictionary<Cursor, long?>? missing = null;
        foreach (var entry in paths.Values)
        {
            if (entry.SeenOn == scan.Number)
            {
                if (entry.Identity is {} id) scan.Replaced?.Remove(id);
            }
            else if (entry.Present)
            {
                entry.Present = false;
                if (entry.Current is {} cursor && cursor.Reader.SessionActivity)
                {
                    if (cursor.ReadOn != scan.Number)
                    {
                        missing ??= [];
                        long? from = missing.GetValueOrDefault(cursor);
                        if (entry.Unread) from = Math.Min(from ?? entry.UnreadFrom, entry.UnreadFrom);
                        missing[cursor] = from;
                    }
                    entry.ClearUnread();
                }
                else
                {
                    scan.IdleAbsent |= entry.Idle;
                    if (entry.Current is {} idle && idle.ReadOn != scan.Number) idle.Reader.BreakBalance();
                    scan.Lost(entry);
                }
            }
            if (entry.UnreadChange)
                scan.ActiveFrom = Math.Min(scan.ActiveFrom ?? entry.UnreadFrom, entry.UnreadFrom);
        }

        if (missing != null)
            foreach (var (cursor, from) in missing) cursor.Reader.Disappeared(from);
        if (scan.Replaced != null)
            foreach (var id in scan.Replaced)
                if (cursors.Remove(id, out var old)) old.Reader.BreakBalance();
    }

    private bool Inspect(string path, Entry entry, Scan scan)
    {
        using var f = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        Opens++;
        var (id,size)=ReadBoundary(f,identify);
        string key=Path.GetFileNameWithoutExtension(path)[9..];
        if(entry.Deferred is {} hint){
            var resume=LogStart.Resume(f,buffer,hint,size,ledger.StartTime,zone);
            entry.InitialOffset=resume.Offset;
            entry.Recover=resume.Uncertain;
            entry.Deferred=null;
            if(resume.Uncertain){FileResets++;entry.Epoch++;}
        }
        Cursor? old=null;
        if(entry.Identity is {} prior)cursors.TryGetValue(prior,out old);
        bool replaced=entry.Identity is {} known && known!=id;
        bool reset=replaced || size<(old?.Offset??entry.InitialOffset);
        if(reset){
            FileResets++;entry.Epoch++;entry.Recover=true;entry.InitialOffset=0;
            entry.LastAppendDay=default;
            if (replaced && entry.Identity is {} previous)
                (scan.Replaced ??= []).Add(previous);
            else
            {
                old?.Reader.BreakBalance();
                cursors.Remove(id);
            }
        }
        entry.Identity=id;
        string generation=LogStart.Key(key,entry.Epoch);
        if(!cursors.TryGetValue(id,out var cursor)){
            var reader=new ActionLogReader(zone,ledger){Generation=generation,Fault=Trace};
            if(entry.Recover){
                reader.RecoverFrom(old?.Reader.LastSequence??-1,old?.Reader.LatestTime??long.MinValue);
                // With a known replacement but no observed high water, copied rows are ambiguous.
                if(reset && old==null)entry.InitialOffset=size;
            }
            cursors[id]=cursor=new Cursor{Reader=reader,Offset=entry.InitialOffset};
        }
        entry.Current=cursor;
        if(cursor.Reader.Generation!=generation){
            ledger.Rewards.Invalidate(generation);ledger.Rewards.Invalidate(cursor.Reader.Generation!);
        }
        if (size < 2) return false;
        if (!cursor.Ready)
        {
            f.ReadExactly(buffer, 0, 2);
            if (buffer[0] != 255 || buffer[1] != 254)
                throw new IOException("Invalid ActionLog BOM");
            cursor.Reader.Feed(buffer.AsSpan(0, 2), true);
            cursor.Offset = Math.Max(2, cursor.Offset);
            // Search backwards using complete UTF-16 rows. Replay forwards so barriers,
            // actor identity and malformed rows follow exactly the live reader's rules.
            long end = cursor.Offset & ~1L;
            long begin = end;
            while (begin > 2)
            {
                long stop = begin;
                begin = Math.Max(2, stop - Chunk);
                f.Position = begin;
                int count = (int)(stop - begin);
                f.ReadExactly(buffer, 0, count);
                string block = System.Text.Encoding.Unicode.GetString(buffer, 0, count);
                int first = begin == 2 ? 0 : block.IndexOf('\n') + 1;
                int last = block.LastIndexOf('\n');
                if (last >= first && (first > 0 || begin == 2) &&
                    block[first..(last + 1)].Split('\n').Any(row => ActionLogReader.BalanceBoundary(row.AsSpan().TrimEnd('\r'))))
                    break;
            }
            if(ResidualFound is {} send){
                var skipped=new Lazy<long?>(()=>CountPrefix(path,id,begin));
                cursor.Reader.LargeResidual=e=>send(Path.GetFileName(path),skipped,e);
            }
            f.Position = begin;
            if (begin > 2) cursor.Reader.SkipPartialLine(null);
            while (f.Position < cursor.Offset)
            {
                int count = (int)Math.Min(Chunk,cursor.Offset - f.Position);
                f.ReadExactly(buffer,0,count);
                cursor.Reader.Feed(buffer.AsSpan(0,count),true);
            }
            if (cursor.Offset > 2)
            {
                bool odd = cursor.Offset % 2 != 0;
                f.Position = cursor.Offset - (odd ? 1 : 2);
                f.ReadExactly(buffer,0,odd ? 1 : 2);
                if (odd || buffer[0] != 10 || buffer[1] != 0)
                    cursor.Reader.SkipPartialLine(odd ? buffer[0] : null);
            }
            cursor.Ready = true;
        }

        long before=cursor.Offset;
        f.Position = cursor.Offset;
        while (f.Position < size)
        {
            int n = f.Read(buffer, 0, (int)Math.Min(Chunk, size - f.Position));
            if (n == 0)
                throw new EndOfStreamException();
            int previousDamage=cursor.Reader.DamagedLines;
            cursor.Reader.Feed(buffer.AsSpan(0, n));
            DamagedLines+=cursor.Reader.DamagedLines-previousDamage;
            cursor.Offset += n;NewBytes+=n;
        }
        if(cursor.Reader.Recovering && !cursor.Reader.AwaitingContinuation){
            if(size==2)cursor.Reader.Recovering=false;
            else if(size>2){
                f.Position=size-2;
                if((size&1)==0 && f.ReadByte()==10 && f.ReadByte()==0)cursor.Reader.Recovering=false;
            }
            Trace?.Invoke($"action_recovery bytes={cursor.Offset-before}");
        }
        return cursor.Offset>before;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct HandleInfo
    {
        public uint Attributes, CreationLo, CreationHi, AccessLo, AccessHi, WriteLo, WriteHi, Volume, SizeHi, SizeLo, Links, IndexHi, IndexLo;
    }

    [DllImport("kernel32", SetLastError = true)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out HandleInfo info);
    static HandleInfo Query(FileStream stream)
    {
        if(!GetFileInformationByHandle(stream.SafeFileHandle,out var info))
            throw new Win32Exception(Marshal.GetLastWin32Error());
        return info;
    }
    static LogIdentity Identity(HandleInfo info)=>new(info.Volume,((ulong)info.IndexHi<<32)|info.IndexLo);
    internal static LogIdentity WindowsIdentity(FileStream f)=>Identity(Query(f));
    internal static long CombineSize(uint high,uint low)=>checked((long)(((ulong)high<<32)|low));
    internal static (LogIdentity Id,long Size) ReadBoundary(FileStream stream,Func<FileStream,LogIdentity>? identify)
    {
        // Portable test readers supply their own identity. Production uses one call.
        if(identify!=null)return (identify(stream),stream.Length);
        var i=Query(stream);
        return (Identity(i),CombineSize(i.SizeHi,i.SizeLo));
    }
    internal static LogBoundary Boundary(FileStream stream)
    {
#if WINDOWS
        var info=ReadBoundary(stream,null);
        return new(info.Id,info.Size);
#else
        // Portable offline readers provide their own identity when polling.
        return new(null,stream.Length);
#endif
    }
}

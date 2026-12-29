using System.IO;
using System.ComponentModel;
using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Meseta.Measurement;

namespace Meseta.WindowsInput;

// Watcher callbacks never touch cursors or measurement state. Poll runs on the log worker.
internal sealed class RewardTail(string folder,TimeZoneInfo zone,RewardBook book,
    Dictionary<string,long>? frozen,Func<FileStream,LogIdentity>? identity=null):IDisposable
{
    static readonly Regex Name=new(@"^RewardLog[0-9]{8}_[0-9]{2}\.txt$",RegexOptions.IgnoreCase|RegexOptions.CultureInvariant);
    static readonly Encoding Unicode=new UnicodeEncoding(false,false,true);
    sealed class Cursor {
        internal long Offset,ObservedLength;
        internal LogIdentity? Identity;
        internal LogListing? Deferred;
        internal bool Skip,Ready,Retry,Partial,Live;
        internal int Epoch,Number;
        internal long Modified;
    }
    readonly Dictionary<string,Cursor> files=new(StringComparer.OrdinalIgnoreCase);
    readonly Dictionary<LogIdentity,string> generations=[];
    readonly byte[] buffer=new byte[65536];
    FileSystemWatcher? watcher;
    long due;
    int pending=1,broken;
    bool first=true;
    readonly HashSet<string> active=new(StringComparer.OrdinalIgnoreCase);
    internal Action<string>? Trace {get;set;}
    internal int Opens {get;private set;}
    private int counter;
    readonly System.Collections.Concurrent.ConcurrentDictionary<string,int> changed=new(StringComparer.OrdinalIgnoreCase);
    static IEnumerable<FileInfo> Logs(string dir)=>new DirectoryInfo(dir).EnumerateFiles("*.txt").Where(x=>Name.IsMatch(x.Name));
    internal static Dictionary<string,long>? Freeze(string dir,FreezeMetrics? metrics=null)=>LogStart.Capture(dir,Name,metrics:metrics);
    void Signal(object sender,FileSystemEventArgs e){
        if(e?.Name is string file && Name.IsMatch(file))changed[file]=(int)e.ChangeType;
        Interlocked.Exchange(ref pending,1);
    }
    internal void Failed(){Interlocked.Exchange(ref broken,1);Interlocked.Exchange(ref pending,1);}
    void Watch(){
        if(watcher!=null)return;
        var w=new FileSystemWatcher(folder,"RewardLog*.txt"){NotifyFilter=NotifyFilters.FileName|NotifyFilters.LastWrite|NotifyFilters.Size};
        try{
            w.Created+=Signal;w.Changed+=Signal;w.Renamed+=Signal;w.Deleted+=Signal;
            w.Error+=(_,_)=>Failed();w.EnableRaisingEvents=true;watcher=w;
        }catch{w.Dispose();throw;}
    }
    public void Dispose(){watcher?.Dispose();watcher=null;}
    static bool Recoverable(Exception e)=>e is IOException or UnauthorizedAccessException or Win32Exception or ArgumentException or InvalidOperationException or NotSupportedException or OverflowException;
    internal void Poll(long now,bool final=false){
        bool notice=Interlocked.Exchange(ref pending,0)!=0,periodic=now>=due;
        if(!notice && !periodic && !final)return;
        if(periodic)due=now+10_000_000_000L;
        bool error=false,readable=false,recover=Interlocked.Exchange(ref broken,0)!=0;
        string cause=final?"final":first?"start":recover?"recovery":periodic?"timer":"notify";
        if(first && (frozen==null||frozen is LogStart {Failed.Count:>0})){book.Errors++;error=true;}
        if(recover){Dispose();book.Errors++;}
        int opened=Opens;
        try{
            if(!final)try{Watch();}catch(Exception e)when(Recoverable(e)){if(Directory.Exists(folder)){book.Errors++;error=true;}}
            string today=TimeZoneInfo.ConvertTime(DateTimeOffset.FromUnixTimeSeconds(now/1_000_000_000),zone).ToString("yyyyMMdd",CultureInfo.InvariantCulture);
            var all=Logs(folder).ToDictionary(f=>f.Name,StringComparer.OrdinalIgnoreCase);
            var latest=all.Keys.Max(StringComparer.OrdinalIgnoreCase);
            foreach(var name in changed.Keys)all.TryAdd(name,new FileInfo(Path.Combine(folder,name)));
            foreach(var (name,f) in all){
                string key=name[9..^4];
                bool daily=key.StartsWith(today,StringComparison.Ordinal);
                bool target=changed.TryRemove(name,out var change);
                if(!files.TryGetValue(key,out var c)){
                    var start=frozen as LogStart;
                    files[key]=c=new(){Offset=frozen?.GetValueOrDefault(name)??0,Number=++counter,
                        Deferred=start!=null && start.Deferred.TryGetValue(name,out var hint)?hint:null,
                        Identity=start!=null && start.Ids.TryGetValue(name,out var id0)?id0:null,
                        Retry=start?.Failed.Contains(name)==true};
                }
                try{
                    long listed=f.Length;
                    if(!daily && !target && !active.Contains(key) && !c.Partial && !c.Retry && name!=latest &&
                       (c.Deferred is {} saved ? saved==new LogListing(listed,f.LastWriteTimeUtc.Ticks) :
                        listed==c.Offset && (!c.Ready || c.Modified==f.LastWriteTimeUtc.Ticks)))continue;
                    using var input=new FileStream(f.FullName,FileMode.Open,FileAccess.Read,FileShare.ReadWrite|FileShare.Delete);
                    Opens++;
                    var (id,limit)=ActionLogTail.ReadBoundary(input,identity);
                    if(generations.TryGetValue(id,out var old)&&old!=key){
                        book.Invalidate(LogStart.Key(old,files[old].Epoch));
                        book.Invalidate(LogStart.Key(key,c.Epoch));c.Retry=true;continue;
                    }
                    generations[id]=key;
                    if(c.Deferred is {} initial){
                        var resume=LogStart.Resume(input,buffer,initial,limit,book.StartTime,zone);
                        c.Offset=resume.Offset;
                        c.Deferred=null;
                        if(limit<initial.Length)book.Errors++;
                        if(resume.Uncertain){book.Invalidate(LogStart.Key(key,c.Epoch));c.Epoch++;}
                    }
                    if(c.Identity.HasValue&&id!=c.Identity || limit<Math.Max(c.Offset,c.ObservedLength)){
                        // New identity, independent stream. Old complete windows retain their epoch.
                        book.Invalidate(LogStart.Key(key,c.Epoch));book.Errors++;
                        c=new(){Epoch=c.Epoch+1,Number=++counter};files[key]=c;
                        Trace?.Invoke($"reward_generation g={c.Number}");
                    }
                    c.Identity=id;c.Retry=false;c.ObservedLength=limit;
                    var gen=LogStart.Key(key,c.Epoch);
                    var before=c.Offset;var lines=book.Lines;var ok=book.Accepted;var dup=book.Duplicates;var no=book.Rejected;
                    if(limit<2){c.Partial=true;Trace?.Invoke($"reward {cause} g={c.Number} list={listed} len={limit} partial={limit}");continue;}
                    if(!c.Ready){
                        if(input.ReadByte()!=255||input.ReadByte()!=254)throw new IOException("RewardLog encoding");
                        c.Offset=Math.Max(2,c.Offset);
                        if(c.Offset>2){
                            input.Position=(c.Offset&~1L)-2;
                            c.Skip=(c.Offset&1)!=0 || input.ReadByte()!=10 || input.ReadByte()!=0;
                            c.Offset&=~1L;
                        }
                        c.Ready=true;
                    }
                    if(limit>c.Offset || daily || first && name==latest)active.Add(key);
                    c.Live|=limit>c.Offset;readable|=daily||c.Live;
                    Read(input,c,gen,limit&~1L);
                    c.Partial=c.Offset!=limit || c.Skip;
                    c.Modified=f.LastWriteTimeUtc.Ticks;
                    Trace?.Invoke($"reward {cause} event={change} g={c.Number} list={listed} len={limit} pos={before}>{c.Offset} partial={limit-c.Offset} rows={book.Lines-lines} accept={book.Accepted-ok} dup={book.Duplicates-dup} reject={book.Rejected-no}");
                }catch(FileNotFoundException){c.Retry=true;Trace?.Invoke($"reward_missing g={c.Number}");}
                catch(Exception e)when(Recoverable(e)){c.Retry=true;error=true;book.Errors++;Trace?.Invoke($"reward_error g={c.Number}");}
            }
        }catch(DirectoryNotFoundException){Dispose();}
        catch(Exception e)when(Recoverable(e)){error=true;book.Errors++;Dispose();}
        first=false;
        book.Monitor=error?"error":readable?"monitoring":"waiting";
        Trace?.Invoke($"scan {cause} open={Opens-opened} monitor={book.Monitor} errors={book.Errors}");
    }
    void Read(FileStream input,Cursor c,string key,long end){
        // Commit offsets only for complete UTF-16LE lines. Re-read partial tails after wake-up.
        while(c.Offset<end){
            int n=(int)Math.Min(end-c.Offset,buffer.Length);
            input.Position=c.Offset;input.ReadExactly(buffer,0,n);
            int from=0;
            for(int i=0;i<n;i+=2){
                if(buffer[i]!=10||buffer[i+1]!=0)continue;
                if(!c.Skip){
                    try{book.Read(key,Unicode.GetString(buffer,from,i-from).TrimEnd('\r'),zone);}
                    catch(DecoderFallbackException){book.Damaged(key);book.Errors++;}
                }
                c.Skip=false;c.Offset+=i+2-from;from=i+2;
            }
            if(from==0){
                if(n<buffer.Length)return;
                c.Skip=true;c.Offset+=n;book.Errors++;book.Damaged(key);
            }
        }
    }
}

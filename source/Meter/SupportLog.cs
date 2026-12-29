using System.IO;
using System.Text;
using System.Globalization;
using Meseta.Storage;
using Meseta.WindowsInput;
namespace MesetaOverlayProbe;
internal static class SupportLog
{
    static string Folder=>Path.Combine(Controller.Folder,"Support");
    static DateTime? lastDay;
    static readonly object writeLock=new();
    internal static bool Disabled {get;set;}
    internal static DateTime? Day(string path,DateTime today,string? first=null){
        string stem=Path.GetFileNameWithoutExtension(path);
        if(DateTime.TryParseExact(stem,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var day) && day.Year<=today.Year+500)return day;
        if(stem.Length==10 && int.TryParse(stem[..4],NumberStyles.None,CultureInfo.InvariantCulture,out int year) && year>today.Year+500){
            if(first?.Length>=10 && DateTime.TryParseExact(first[..10],"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var written)
                && written.Year+543==year && first[4..10]==stem[4..])return written;
        }
        return null;
    }
    internal static void Rotate(DateTime today){
        if(Disabled)return;
        lock(writeLock){
            LargeResidualLog.Rotate(Folder,today);
            lastDay=today;
        }
    }
    internal static void Add(string message)=>AddAt(message,DateTime.Now);
    internal static void AddAt(string message,DateTime local){
        if(Disabled)return;
        try{
            var safe=DiagnosticPaths.Clean(message.Replace('\n',' ').Replace('\r',' '));
            lock(writeLock){
                if(lastDay!=local.Date)Rotate(local.Date);
                ManagedFiles.Append(Path.Combine(Folder,local.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture)+".txt"),
                    LargeResidualLog.Daily,local.ToString("O",CultureInfo.InvariantCulture)+" "+safe+"\n");
            }
        }catch(Exception){ }
    }

    // Read-only import of recognisable pre-1.77 daily diagnostics. Never adopt them.
    static bool Legacy(string[] lines,DateTime day){
        return lines.Length>0 && lines.All(line=>{
            int i=line.IndexOf(' ');
            return i>=19 && DateTimeOffset.TryParseExact(line[..i],"O",CultureInfo.InvariantCulture,DateTimeStyles.None,out var time)
               && time.Date==day;
        }) && lines.Any(s=>s.Contains(" 起動　")||s.Contains(" start id=")||s.Contains(" lifecycle stage=")
            ||s.Contains(" NGS")||s.Contains(" RewardLog ")||s.Contains(" ActionLog ")||s.Contains("data\\sessions.sqlite3",StringComparison.OrdinalIgnoreCase));
    }
    internal static void Export(string file)=>ExportAt(file,DateTime.Today);
    internal static void ExportAt(string file,DateTime today){
        var selected=new List<(DateTime Day,string[] Lines)>();
        var target=Path.GetFullPath(file);
        if(string.Equals(Path.GetDirectoryName(target),Path.GetFullPath(Folder),StringComparison.OrdinalIgnoreCase) &&
            Path.GetFileName(target).Length==14 && target.EndsWith(".txt",StringComparison.OrdinalIgnoreCase))
            throw new IOException("日別原本と重なる出力先は使用できません。別の名前を選んでください。");
        lock(writeLock){
            Rotate(today);
            foreach(var path in ManagedFiles.ListFiles(Folder)){
                var name=Path.GetFileName(path);
                if(name.Length!=14 || !name.EndsWith(".txt",StringComparison.Ordinal))continue;
                if(Day(path,today) is DateTime date && (date<today.AddDays(-6)||date>today))continue;
                try{
                    bool mine=ManagedFiles.IsOwned(path,LargeResidualLog.Daily);
                    var bytes=mine?ManagedFiles.ReadOwned(path,LargeResidualLog.Daily):ManagedFiles.ReadRegular(path);
                    var lines=new UTF8Encoding(false,true).GetString(bytes).TrimStart('\uFEFF').Replace("\r\n","\n").TrimEnd('\n').Split('\n');
                    if(Day(path,today,lines[0]) is not DateTime d || d<today.AddDays(-6) || d>today)continue;
                    if(mine||Legacy(lines,d))selected.Add((d,lines));
                }catch(Exception){ /* Omit unreadable and unverified inputs. */ }
            }
        }
        if(selected.Count==0)throw new IOException("統合できる直近7日間の通常診断がありません。保存先を確認してください。");
        var text=string.Join(Environment.NewLine,selected.OrderBy(x=>x.Day).SelectMany(x=>x.Lines).Select(DiagnosticPaths.Clean))+Environment.NewLine;
        ManagedFiles.WriteNew(file,Encoding.UTF8.GetBytes(text));
    }
}

// The attempt clock is deliberately unrelated to the session epoch and log cursors.
// Only fixed stage names, counts, durations and exception types cross this boundary.
internal sealed class StartAudit
{
    static long Tick()=>System.Diagnostics.Stopwatch.GetTimestamp();
    readonly long origin=Tick();
    readonly string token=Guid.NewGuid().ToString("N");
    long written,request=long.MinValue;
    internal static bool WithinLimit(long elapsed,long frequency)=>elapsed>=0 && elapsed<=frequency;
    internal StartAudit(bool prompt)=>Record(origin,"press",prompt?"prompt=1":"prompt=0",null);
    internal static string Ms(long ticks)=>(ticks*1000d/System.Diagnostics.Stopwatch.Frequency).ToString("F3",CultureInfo.InvariantCulture);
    void Record(long now,string step,string fields,long? since){
        long frequency=System.Diagnostics.Stopwatch.Frequency;
        if(step=="request")Interlocked.Exchange(ref request,now);
        string ticks=$" ticks={now-origin} frequency={frequency}";
        if(step is "internal.start" or "ui.render" or "ui.first_income" && Interlocked.Read(ref request) is var r && r!=long.MinValue){
            ticks+=$" request_ticks={now-r} request_ms={Ms(now-r)}";
            if(step=="ui.render")ticks+=WithinLimit(now-r,frequency)?" within_1000ms=1":" within_1000ms=0";
        }
        var duration=since.HasValue?" duration_ms="+Ms(now-since.Value):"";
        var began=Tick();
        SupportLog.Add($"start id={token} ms={Ms(now-origin)} stage={step}{duration}{ticks} diag_ms={Ms(Interlocked.Read(ref written))} {fields}".TrimEnd());
        Interlocked.Add(ref written,Tick()-began);
    }
    internal long Mark(string step,string fields="",long? since=null){
        Record(Tick(),step,fields,since);
        return Tick();
    }
    internal T Time<T>(string step,Func<T> run,Func<T,string>? describe=null){
        long t=Mark(step+".begin");
        try{
            T result=run();
            var now=Tick();
            string fields;
            try{fields=describe?.Invoke(result)??"ok";}catch(Exception){fields="metrics=unavailable";}
            Record(now,step+".end",fields,t);
            return result;
        }catch(Exception e){Mark(step+".failed",e.GetType().Name,t);throw;}
    }
    internal static void Exit(StartAudit? attempt,string step){
        if(attempt!=null)attempt.Mark(step);else SupportLog.Add("lifecycle stage="+step);
    }
}

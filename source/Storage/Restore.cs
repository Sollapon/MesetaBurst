using System.Text.Json;
using Meseta.Measurement;
using Stamp=Meseta.Storage.ManagedFiles.Stamp;
namespace Meseta.Storage;

public sealed partial class SessionStore
{
    const string Pending="restore.pending",Preferences="settings.json";
    string Marker=>Path.Combine(root,Pending);
    string Settings=>Path.Combine(root,Preferences);
    static readonly Dictionary<string,Stamp?> loadedSettings=new(StringComparer.OrdinalIgnoreCase);

    static void LegacyPreferences(byte[] bytes){
        using var doc=JsonDocument.Parse(bytes);
        var p=doc.RootElement;
        if(p.ValueKind!=JsonValueKind.Object||p.TryGetProperty("MainWindowPixels",out _)||
           p.EnumerateObject().GroupBy(x=>x.Name).Any(g=>g.Count()!=1))throw FileGuard.Uncertain();
        foreach(string k in new[]{"Visible","Colors","Fields","Scale","Rows","AutoBackup","Enabled","Prompt","Pinned","Left","Top","HistoryVisible"})
            if(!p.TryGetProperty(k,out var value)||value.ValueKind==JsonValueKind.Null)throw FileGuard.Uncertain();
        foreach(string k in new[]{"AutoBackup","Enabled","Prompt","Pinned","HistoryVisible"})_=p.GetProperty(k).GetBoolean();
        foreach(string k in new[]{"Left","Top","Scale"})if(!double.IsFinite(p.GetProperty(k).GetDouble()))throw FileGuard.Uncertain();
        if(p.GetProperty("Scale").GetDouble()<=0||p.GetProperty("Rows").GetInt32() is <0 or >10||
           p.GetProperty("Visible").Deserialize<bool[]>() is not {Length:7}||
           p.GetProperty("Colors").Deserialize<string[]>() is not {Length:3} colors||
           colors.Any(string.IsNullOrWhiteSpace)||p.GetProperty("Fields").Deserialize<Dictionary<string,int[]>>() is not {} fields||
           fields.Values.Any(x=>x==null))throw FileGuard.Uncertain();
    }
    public static byte[]? ReadSettings(string path,Action<byte[]>? validateLegacy=null){
        path=FileGuard.Full(path);
        if(Path.GetFileName(path)!=Preferences){
            try{return ManagedFiles.ReadRegular(path);}catch(FileNotFoundException){return null;}
        }
        lock(ManagedFiles.Gate){
            var data=ManagedFiles.Inspect(path,Preferences,bytes=>{
                LegacyPreferences(bytes);validateLegacy?.Invoke(bytes);
            });
            loadedSettings[path]=data?.Stamp;return data?.Bytes;
        }
    }
    public static void Atomic(string file,byte[] bytes){
        file=FileGuard.Full(file);
        if(Path.GetFileName(file)!=Preferences){ManagedFiles.WriteNew(file,bytes);return;}
        lock(ManagedFiles.Gate){
            loadedSettings.TryGetValue(file,out var stamp);
            loadedSettings[file]=ManagedFiles.Publish(file,Preferences,bytes,stamp);
        }
    }
    // Persist identities before installing either new image. Separate rollback identities
    // allow another crash while either half is being recovered.
    sealed record Journal(string Name,Stamp Backup,bool Existed,Stamp OldDb,Stamp? OldPrefs,
        Stamp? NewDb=null,Stamp? NewPrefs=null,Stamp? RecoveredDb=null,Stamp? RecoveredPrefs=null,bool Complete=false);
    Stamp Mark(Journal journal,Stamp? previous)
        =>ManagedFiles.Publish(Marker,Pending,JsonSerializer.SerializeToUtf8Bytes(journal),previous);
    void Recover(){
        var pending=ManagedFiles.Inspect(Marker,Pending);
        if(pending==null)return;
        var marker=pending.Stamp;
        Journal j=JsonSerializer.Deserialize<Journal>(pending.Bytes)??throw Bad();
        if(!j.Complete){
            if(Path.GetFileName(j.Name)!=j.Name||!j.Name.StartsWith("before-restore",StringComparison.Ordinal)||
               !j.Name.EndsWith(".zip",StringComparison.Ordinal))throw Bad();
            string fallback=Path.Combine(root,"Backups",j.Name);
            ManagedFiles.WhileOwned(fallback,"before-restore",j.Backup,copy=>{
                var old=Unpack(copy.Bytes);
                if(j.OldDb.Hash!=ManagedFiles.Digest(old.Image)||databaseStamp==null||
                   databaseStamp!=j.OldDb&&databaseStamp!=j.NewDb&&databaseStamp!=j.RecoveredDb)throw FileGuard.Uncertain();
                var prefs=ManagedFiles.Inspect(Settings,Preferences)?.Stamp;
                if(prefs!=j.OldPrefs&&(prefs==null||prefs!=j.NewPrefs&&prefs!=j.RecoveredPrefs))throw FileGuard.Uncertain();
                if(!saved.AsSpan().SequenceEqual(old.Image)){
                    preparingImage=s=>marker=Mark(j=j with {RecoveredDb=s},marker);
                    try{SaveImage(old.Image);}finally{preparingImage=null;}
                    db.Dispose();db=OpenImage(old.Image);
                }
                if(j.Existed){
                    if(prefs?.Hash!=ManagedFiles.Digest(old.Settings))
                        prefs=ManagedFiles.Publish(Settings,Preferences,old.Settings,prefs,s=>marker=Mark(j=j with {RecoveredPrefs=s},marker));
                }else if(prefs!=null){
                    if(prefs!=j.NewPrefs||!ManagedFiles.Delete(Settings,Preferences,prefs))throw FileGuard.Uncertain();
                    prefs=null;
                }
                loadedSettings[Settings]=prefs;
            });
        }
        if(!ManagedFiles.Delete(Marker,Pending,marker))throw FileGuard.Uncertain();
    }
    public bool RecoveryRequired{get;private set;}
    public void Restore(List<Checkpoint> rows,byte[] settings,byte[]? previous,string? sourcePath=null){
        lock(ManagedFiles.Gate){
            if(RecoveryRequired||ManagedFiles.Inspect(Marker,Pending)!=null)throw Bad();
            if(History().Any(x=>x.Status=="active"))throw new InvalidOperationException("計測中は復元できません。");
            if(rows.Select(s=>s?.Id).Distinct().Count()!=rows.Count)throw Bad();
            foreach(var row in rows){Validate(row);if(row.Status=="active")throw Bad();}
            using var payload=JsonDocument.Parse(settings);
            if(payload.RootElement.ValueKind!=JsonValueKind.Object)throw Bad();
            // Only the validated startup load can register legacy preferences.
            var disk=ManagedFiles.Inspect(Settings,Preferences);
            if(loadedSettings.TryGetValue(Settings,out var seen)&&seen!=disk?.Stamp)throw FileGuard.Uncertain();
            validated.TryGetValue(rows,out var input);
            if(sourcePath!=null&&(input==null||!StringComparer.OrdinalIgnoreCase.Equals(input.Path,FileGuard.Full(sourcePath))))throw FileGuard.Uncertain();
            if(input!=null&&(input.Rows!=RowHash(rows)||input.Settings!=ManagedFiles.Digest(settings)))throw FileGuard.Uncertain();
            var archive=Before("restore",previous??disk?.Bytes??[],input);
            var j=new Journal(Path.GetFileName(archive.Path),archive.Stamp,previous!=null||disk!=null,databaseStamp!,disk?.Stamp);
            var marker=Mark(j,null);
            try{
                ManagedFiles.WhileOwned(archive.Path,"before-restore",archive.Stamp,_=>{
                    loadedSettings[Settings]=ManagedFiles.Publish(Settings,Preferences,settings,disk?.Stamp,
                        s=>marker=Mark(j=j with {NewPrefs=s},marker));
                    preparingImage=s=>marker=Mark(j=j with {NewDb=s},marker);
                    try{ReplaceRows(rows);}finally{preparingImage=null;}
                    marker=Mark(j with {Complete=true},marker);
                });
            }catch{
                try{Recover();}catch{RecoveryRequired=true;throw;}
                throw;
            }
            ManagedFiles.Delete(Marker,Pending,marker);
        }
    }
}

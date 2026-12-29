using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using System.Globalization;
using System.Text;
namespace Meseta.Storage;

public sealed partial class SessionStore
{
    record Daily(string Day,string Name,string Hash,long Created,string Id,string Parent){
        internal ManagedFiles.Stamp Stamp=>new(Parent,Id,Created,Hash);
    }
    record Index(string Day,string Signature,List<Daily> Files);
    static string Signature(SqliteConnection source,SqliteTransaction tx,byte[] settings){
        using var h=IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var prefs=JsonNode.Parse(settings)!.AsObject();
        foreach(var property in new[]{"MainWidth","MainHeight","MainLeft","MainTop","MainWindowPixels","Left","Top","Scale","Diagnostics"})prefs.Remove(property);
        h.AppendData(JsonSerializer.SerializeToUtf8Bytes(prefs));
        using var cmd=source.CreateCommand();cmd.Transaction=tx;
        cmd.CommandText="SELECT payload FROM sessions ORDER BY id";
        using var reader=cmd.ExecuteReader();
        while(reader.Read()){
            var row=JsonNode.Parse(reader.GetString(0))!.AsObject();row.Remove("Version");
            h.AppendData(JsonSerializer.SerializeToUtf8Bytes(row));
        }
        return Convert.ToHexString(h.GetHashAndReset());
    }
    public static bool Periodic(string dbPath,string folder,byte[] settings,DateTime today){
        if(JsonNode.Parse(settings)?["AutoBackup"]?.GetValue<bool>()==false)return false;
        const string Ledger="periodic.json",Purpose="periodic-backup";
        folder=ManagedFiles.EnsureDirectory(folder);
        var stamp=today.ToString("yyyyMMdd",CultureInfo.InvariantCulture);
        string manifest=Path.Combine(folder,Ledger);
        // Older ledgers lack file IDs. Preserve that entire set as unmanaged.
        string migrated=Path.Combine(folder,"periodic-177.json");
        if(ManagedFiles.HasRecord(migrated)||File.Exists(migrated)||
           File.Exists(manifest)&&!ManagedFiles.HasRecord(manifest))manifest=migrated;
        var ledger=ManagedFiles.Inspect(manifest,Ledger);
        var state=ledger==null?new Index("","",[]):JsonSerializer.Deserialize<Index>(ledger.Bytes)??throw Bad();
        if(ledger!=null){
            if(state.Files is not {Count:>=1 and <=7}||state.Signature is not {Length:64}||
               state.Files.Any(d=>d==null||d.Hash is not {Length:64}||string.IsNullOrEmpty(d.Id)||string.IsNullOrEmpty(d.Parent)||
                   !DateTime.TryParseExact(d.Day,"yyyyMMdd",CultureInfo.InvariantCulture,DateTimeStyles.None,out _)||
                   !System.Text.RegularExpressions.Regex.IsMatch(d.Name,@"\Adaily-"+d.Day+@"-[0-9a-f]{32}\.zip\z"))||
               state.Files.Select(x=>x.Name).Distinct().Count()!=state.Files.Count||state.Files[^1].Day!=state.Day)throw Bad();
        }
        if(state.Day==stamp||state.Files.Any(x=>x.Day==stamp))return false;
        var image=DiskImage(dbPath);
        using var source=OpenImage(image);
        using var tx=source.BeginTransaction(deferred:true);
        var signature=Signature(source,tx,settings);
        tx.Commit();
        if(signature==state.Signature)return false;
        var name="daily-"+stamp+"-"+Guid.NewGuid().ToString("N")+".zip";
        string path=Path.Combine(folder,name);
        var zip=Pack(image,settings);
        var created=ManagedFiles.Publish(path,Purpose,zip,null);
        var current=new Daily(stamp,name,created.Hash,created.Created,created.Id,created.Parent);
        // A modified, missing or locked file is never counted towards the seven.
        // If any of the seven is uncertain we retire no files on this run.
        var verified=new List<Daily>();
        if(state.Files.Count<7)verified.AddRange(state.Files);
        else foreach(var prior in state.Files){
            try{
                if(ManagedFiles.Inspect(Path.Combine(folder,prior.Name),Purpose)?.Stamp==prior.Stamp)
                    verified.Add(prior);
            }catch(Exception e)when(e is IOException or UnauthorizedAccessException){/* unverified */}
        }
        var excess=verified.Count==7?verified[0]:null;
        var keep=verified.Append(current).TakeLast(7).ToList();
        ManagedFiles.WhileOwned(path,Purpose,created,copy=>{
            if(!copy.Bytes.AsSpan().SequenceEqual(zip))throw Bad();
            var updated=JsonSerializer.SerializeToUtf8Bytes(new Index(stamp,signature,keep));
            var committed=ManagedFiles.Publish(manifest,Ledger,updated,ledger?.Stamp);
            if(excess!=null){
                try{
                    ManagedFiles.WhileOwned(manifest,Ledger,committed,_=>{
                        // Pin every retained generation until the candidate is checked
                        // and removed. The new generation is already pinned above.
                        void Pin(int i){
                            if(i==keep.Count-1){
                                ManagedFiles.Delete(Path.Combine(folder,excess.Name),Purpose,excess.Stamp);
                                return;
                            }
                            var d=keep[i];
                            ManagedFiles.WhileOwned(Path.Combine(folder,d.Name),Purpose,d.Stamp,_=>Pin(i+1));
                        }
                        Pin(0);
                    });
                }catch(Exception e)when(e is IOException or UnauthorizedAccessException){/* retain on uncertainty */}
            }
        });
        return true;
    }
}

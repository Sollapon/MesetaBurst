using System.Text;
using System.Text.Json;
using static Meseta.Storage.FileGuard;
namespace Meseta.Storage;

// User-selected JSON files are not managed logs. There is no automatic cleanup,
// adoption of unmarked files or directory-wide replacement permission.
public sealed class JsonDestination : IDisposable
{
    readonly FileGuard folder;
    readonly FileGuard receipts;
    public JsonDestination(string target,string data){
        folder=new FileGuard(target);
        try{receipts=new FileGuard(Path.Combine(data,"ExportReceipts"),create:true);}
        catch{folder.Dispose();throw;}
    }
    public void Dispose(){receipts.Dispose();folder.Dispose();}

    // Private, immutable receipts. Copying either the JSON or its receipt to a new
    // file changes the observed ID. No target path or session ID is stored in clear.
    static string Digest(params string[] fields)=>ManagedFiles.Digest(Encoding.UTF8.GetBytes(string.Join('\0',fields)));
    string Key(string path,Guid id,Item data)=>Digest("session-json-1",folder.ParentId,path,id.ToString("N"),data.Identity.Id);
    string ProofPath(string key)=>Path.Combine(receipts.Folder,key+".proof");
    string Seal(string key,Item data,Item proof)=>Digest(key,receipts.ParentId,proof.Identity.Id,data.Length.ToString(System.Globalization.CultureInfo.InvariantCulture));
    byte[] Receipt(string key,Item item,Item proof,string hash)=>Encoding.ASCII.GetBytes(Seal(key,item,proof)+hash);
    sealed record Approval(string Key,string ProofId,string Hash);

    Approval? Verify(string path,Guid id,Item data,Item proof){
        if(proof.Length!=128)return null;
        var bytes=proof.Bytes();
        string key=Key(path,id,data);
        // A different size or creation identity is enough to reject a candidate.
        // Do not parse arbitrary legacy or copied files to authorize replacement.
        if(!bytes.AsSpan(0,64).SequenceEqual(Encoding.ASCII.GetBytes(Seal(key,data,proof))))return null;
        var hash=ManagedFiles.Digest(data.Bytes());
        return bytes.AsSpan().SequenceEqual(Receipt(key,data,proof,hash))?new(key,proof.Identity.Id,hash):null;
    }
    Approval? Candidate(string path,Guid id){
        try{
            using var item=folder.Existing(path);
            if(item==null)return null;
            using var proof=receipts.Existing(ProofPath(Key(path,id,item)));
            return proof==null?null:Verify(path,id,item,proof);
        }catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){
            // A link, locked file or damaged receipt does not authorize replacement.
            return null;
        }
    }
    static IOException Changed()=>new("確認したファイルまたは管理記録が変わりました。出力先を確認し、もう一度保存してください。");

    public readonly record struct Result(string Path,bool Declined,string? Notice=null);
    public Result Write(IEnumerable<string> options,Guid id,byte[] json,Func<string,bool> confirm,Action<string> attempting){
        using(var encoded=JsonDocument.Parse(json))
            if(encoded.RootElement.GetProperty("Id").GetGuid()!=id)throw Changed();
        foreach(var name in options){
            folder.Check();receipts.Check();
            string path=folder.Local(name);
            if(!path.EndsWith(".json",StringComparison.OrdinalIgnoreCase))throw Uncertain();
            attempting(path);
            FileAttributes attributes;
            try{attributes=File.GetAttributes(path);}
            catch(FileNotFoundException){return Publish(path,id,json,null);}
            if((attributes&(FileAttributes.Directory|FileAttributes.ReparsePoint|FileAttributes.Device))!=0)continue;
            var approval=Candidate(path,id);
            if(approval==null)continue;
            // No stream, database lock or worker lock is held during user interaction.
            if(!confirm(path))return new(path,true);
            return Publish(path,id,json,approval);
        }
        throw new IOException("利用できるファイル名がありません。");
    }

    Result Publish(string path,Guid id,byte[] json,Approval? approval){
        folder.Check();receipts.Check();
        using var original=approval==null?null:folder.Existing(path,true)??throw Changed();
        using var previous=approval==null?null:receipts.Existing(ProofPath(approval.Key),true)??throw Changed();
        void Recheck(){
            if(approval!=null&&Verify(path,id,original!,previous!)!=approval)throw Changed();
        }
        Recheck();
        using var stage=folder.Stage();
        try{
            stage.Put(json);
            var key=Key(path,id,stage);
            using var proof=new Item(receipts,ProofPath(key),create:true);
            try{
                var hash=ManagedFiles.Digest(json);
                proof.Put(Receipt(key,stage,proof,hash));
                if(Verify(path,id,stage,proof)!=new Approval(key,proof.Identity.Id,hash))throw Changed();
                Recheck();
                // Both renames reject a new occupant. The original stays open on
                // its verified handle until publication is complete.
                var prior=Path.Combine(folder.Folder,".mb-"+Guid.NewGuid().ToString("N")+".prior");
                try{
                    original?.MoveTo(prior);
                    stage.MoveTo(path);
                }catch(Exception failure){
                    if(original?.Location==prior&&stage.Location!=path){
                        try{original.MoveTo(path);}
                        catch(Exception rollback){
                            throw new IOException($"元のファイルを {prior} に保全しました。出力先の競合を確認してください。",new AggregateException(failure,rollback));
                        }
                    }
                    throw;
                }
                if(original!=null){
                    try{
                        Recheck();original.Remove();previous!.Cleanup();
                    }catch(Exception ex)when(ex is IOException or UnauthorizedAccessException){
                        return new(path,false,"出力済みです。置換前のファイルを保管しました。"+prior);
                    }
                }
                return new(path,false);
            }catch{if(stage.Location!=path)proof.Cleanup();throw;}
        }catch{if(stage.Location!=path)stage.Cleanup();throw;}
    }
}

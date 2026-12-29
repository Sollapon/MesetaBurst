using System.Security.Cryptography;
using System.Text;
using static Meseta.Storage.FileGuard;
namespace Meseta.Storage;

// Only the startup dialog needs these paths. Keep them out of diagnostic messages.
public sealed class DatabasePriorException : IOException
{
    public string PriorPath { get; }
    internal DatabasePriorException(string prior,Exception cause)
        :base("履歴DBの更新用退避先を確認できません。",cause)=>PriorPath=prior;
}

/// <summary>Managed output only. User-selected paths use WriteNew and never receive metadata.</summary>
public static class ManagedFiles
{
    internal static readonly object Gate=new();
    // Slow optional TSV output must not hold the database or ordinary diagnostics lock.
    static readonly object dailyGate=new(),residualGate=new(),rewardGate=new(),boostGate=new();
    static object GateFor(string purpose)=>purpose switch{
        "support.daily"=>dailyGate,"support.residual"=>residualGate,"support.reward"=>rewardGate,
        "support.boost"=>boostGate,_=>Gate
    };
    internal sealed record Stamp(string Parent,string Id,long Created,string Hash);
    internal sealed record Snapshot(Stamp Stamp,byte[] Bytes);
    internal static string Digest(byte[] data)=>Convert.ToHexString(SHA256.HashData(data));
    static string Token(string key)=>Digest(Encoding.UTF8.GetBytes(key))[..32];
    static string Prefix(string file)=>".mb-"+Token(Path.GetFileName(file))+"-";
    static string Prior(string file)=>Path.Combine(Path.GetDirectoryName(file)!,Prefix(file)+"prior");
    static string Receipt(string file,string id)=>Path.Combine(Path.GetDirectoryName(file)!,Prefix(file)+Token(id)+".proof");
    static byte[] Proof(string file,string purpose,Stamp stamp,Item receipt){
        ArgumentException.ThrowIfNullOrWhiteSpace(purpose);
        return System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new {
            Owner="MesetaBurst-1",Name=Path.GetFileName(file),Purpose=purpose,File=stamp,Receipt=receipt.Identity.Id
        });
    }
    static Stamp Describe(FileGuard parent,Item target,byte[] data)=>new(parent.ParentId,target.Identity.Id,target.Identity.Created,Digest(data));

    // Immutable self-identifying receipts. Copying either side, even with identical bytes,
    // changes its file identity. No existing receipt is opened for writing.
    sealed class Owned : IDisposable
    {
        readonly string file,purpose;
        internal readonly Item Data,ReceiptFile;
        internal readonly Snapshot Snapshot;
        internal Owned(FileGuard parent,string file,string purpose,Item item,bool modify,bool adopt=false){
            this.file=file;this.purpose=purpose;Data=item;
            try{
                string path=Receipt(file,item.Identity.Id);
                if(!adopt)ReceiptFile=parent.Existing(path,modify)??throw Uncertain();
                var bytes=Data.Bytes();var stamp=Describe(parent,Data,bytes);
                Snapshot=new(stamp,bytes);
                if(adopt){
                    ReceiptFile=new Item(parent,path,create:true);
                    try{ReceiptFile.Put(Proof(file,purpose,stamp,ReceiptFile));}
                    catch{ReceiptFile.Cleanup();throw;}
                }
                if(ReceiptFile==null)throw Uncertain();
                Check();
            }catch{ReceiptFile?.Dispose();if(!adopt)item.Dispose();throw;}
        }
        internal void Check(){
            if(!ReceiptFile.Bytes().AsSpan().SequenceEqual(Proof(file,purpose,Snapshot.Stamp,ReceiptFile))||
                !Data.Bytes().AsSpan().SequenceEqual(Snapshot.Bytes))throw Uncertain();
        }
        internal void Remove(){
            Check();Data.Remove();ReceiptFile.Cleanup();
        }
        public void Dispose(){ReceiptFile.Dispose();Data.Dispose();}
    }
    // A crash can occur between the two non-overwriting handle renames. Only the
    // recorded old file, verified with its own receipt, can fill a missing slot.
    static Owned? Open(FileGuard parent,string file,string purpose,bool modify){
        var item=parent.Existing(file,modify);
        if(item!=null)return new(parent,file,purpose,item,modify);
        var prior=parent.Existing(Prior(file),true);
        if(prior==null)return null;
        var old=new Owned(parent,file,purpose,prior,true);
        try{old.Check();old.Data.MoveTo(file);return old;}
        catch{old.Dispose();throw;}
    }
    static FileGuard Parent(string file,bool create=false)=>new(Path.GetDirectoryName(file)!,create);
    // Opening an intact DB normally bypasses the prior slot. Validate it before
    // legacy adoption, recovery or any writes. Leave both generations in place.
    internal static void CheckDatabasePrior(string file,string purpose){
        lock(Gate){
            using var dir=Parent(file);
            string prior=Prior(file);
            try{
                var item=dir.Existing(prior,true);
                if(item==null)return;
                using var previous=new Owned(dir,file,purpose,item,true);
            }catch(Exception e)when(e is IOException or UnauthorizedAccessException or OverflowException){
                throw new DatabasePriorException(prior,e);
            }
        }
    }
    public static string EnsureDirectory(string path){
        using var folder=new FileGuard(path,true);return folder.Folder;
    }
    public static string[] ListFiles(string folder){
        using var dir=new FileGuard(folder);dir.Check();
        return Directory.GetFiles(dir.Folder,"*",SearchOption.TopDirectoryOnly);
    }
    internal static bool HasRecord(string file){
        file=Full(file);using var dir=Parent(file);
        return Directory.EnumerateFileSystemEntries(dir.Folder,Prefix(file)+"*").Any();
    }
    public static byte[] ReadRegular(string file){
        file=Full(file);using var dir=Parent(file);
        using var item=dir.Existing(file)??throw new FileNotFoundException();
        return item.Bytes();
    }
    public static void Probe(string folder){
        using var dir=new FileGuard(folder,true);using var item=dir.Stage();
        try{
            item.Put([1]);
            item.MoveTo(Path.Combine(dir.Folder,".mb-"+Guid.NewGuid().ToString("N")+".tmp"));
            if(!item.Bytes().AsSpan().SequenceEqual(new byte[]{1}))throw Uncertain();
        }finally{item.Remove();}
    }
    public static void WriteNew(string file,byte[] data){
        file=Full(file);using var dir=Parent(file);using var tmp=dir.Stage();
        try{tmp.Put(data);tmp.MoveTo(file);}
        catch{tmp.Cleanup();throw;}
    }
    internal static Snapshot? Inspect(string file,string purpose,Action<byte[]>? legacy=null){
        lock(GateFor(purpose)){
            file=Full(file);using var dir=Parent(file);
            if(legacy!=null){
                using var candidate=dir.Existing(file);
                if(candidate!=null){
                    if(!Directory.EnumerateFileSystemEntries(dir.Folder,Prefix(file)+"*").Any()){
                        var data=candidate.Bytes();
                        legacy(data);
                        if(!candidate.Bytes().AsSpan().SequenceEqual(data))throw Uncertain();
                        using var owned=new Owned(dir,file,purpose,candidate,false,true);
                        return owned.Snapshot;
                    }
                }
            }
            using var old=Open(dir,file,purpose,false);return old?.Snapshot;
        }
    }
    public static byte[] ReadOwned(string file,string purpose)=>Inspect(file,purpose)?.Bytes??throw new FileNotFoundException();
    public static bool IsOwned(string file,string purpose){
        try{return Inspect(file,purpose)!=null;}catch(Exception e)when(e is IOException or UnauthorizedAccessException){return false;}
    }
    internal static void WhileOwned(string file,string purpose,Stamp expected,Action<Snapshot> use){
        lock(GateFor(purpose)){
            file=Full(file);using var dir=Parent(file);
            using var owned=Open(dir,file,purpose,false)??throw Uncertain();
            if(owned.Snapshot.Stamp!=expected)throw Uncertain();
            use(owned.Snapshot);
        }
    }
    public static bool DeleteOwned(string file,string purpose)=>Delete(file,purpose,null);
    internal static bool Delete(string file,string purpose,Stamp? expected){
        try{
            var gate=GateFor(purpose);
            if(!Monitor.TryEnter(gate))return false;
            try{
                file=Full(file);using var dir=Parent(file);
                using var owned=Open(dir,file,purpose,true);
                if(owned==null||expected!=null&&owned.Snapshot.Stamp!=expected)return false;
                owned.Remove();return true;
            }finally{Monitor.Exit(gate);}
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException){return false;}
    }
    public static void Write(string file,string purpose,byte[] data)=>Update(file,purpose,_=>data,false,null);
    public static void Append(string file,string purpose,string text,string? header=null){
        Update(file,purpose,old=>{
            // Called under the purpose gate with the current owned file held exclusively.
            // Reject a same-day schema mismatch before creating either staging file.
            var firstLine=Encoding.UTF8.GetBytes(header??"");
            if(header!=null && old!=null && !old.AsSpan().StartsWith(firstLine))
                throw new InvalidDataException("診断原本の列が異なるため追記できません。");
            byte[] prefix=old??firstLine;
            var append=Encoding.UTF8.GetBytes(text);
            var data=new byte[checked(prefix.Length+append.Length)];
            prefix.CopyTo(data,0);append.CopyTo(data,prefix.Length);return data;
        },false,null);
    }
    internal static Stamp Publish(string file,string purpose,byte[] data,Stamp? expected,Action<Stamp>? prepared=null)
        =>Update(file,purpose,_=>data,true,expected,prepared);
    static Stamp Update(string file,string purpose,Func<byte[]?,byte[]> content,bool compare,Stamp? expected,Action<Stamp>? prepared=null){
        lock(GateFor(purpose)){
            file=Full(file);using var dir=Parent(file,true);
            using var old=Open(dir,file,purpose,true);
            if(compare&&old?.Snapshot.Stamp!=expected)throw Uncertain();
            var data=content(old?.Snapshot.Bytes);
            var prior=Prior(file);
            if(old!=null){
                // Interrupted after publication. Do not treat an unknown neighbour as trash.
                var leftover=dir.Existing(prior,true);
                if(leftover!=null){
                    using var previous=new Owned(dir,file,purpose,leftover,true);
                    previous.Remove();
                }
            }
            using var stage=dir.Stage();
            Owned? next=null;
            try{
                stage.Put(data);
                next=new Owned(dir,file,purpose,stage,true,true);
                try{
                    prepared?.Invoke(next.Snapshot.Stamp);
                    next.Check();old?.Check();
                    old?.Data.MoveTo(prior);
                    try{stage.MoveTo(file);}
                    catch{old?.Data.MoveTo(file);throw;}
                }catch{if(stage.Location!=file)next.ReceiptFile.Cleanup();throw;}
                if(old!=null)try{old.Remove();}catch(Exception e)when(e is IOException or UnauthorizedAccessException){}
                return next.Snapshot.Stamp;
            }catch{if(stage.Location!=file)stage.Cleanup();throw;}
            finally{next?.Dispose();}
        }
    }
}

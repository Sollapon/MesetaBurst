using System.IO.Compression;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using Meseta.Measurement;
namespace Meseta.Storage;

public sealed partial class SessionStore
{
    static InvalidOperationException Changed()=>new("保存履歴または選択が変わりました。一覧を更新して削除対象をもう一度確認してください。");
    public int Remove(Guid[] ids,Guid[] expectedIds,byte[] settings){
        var targets=ids.ToHashSet();var confirmed=expectedIds.ToHashSet();
        if(RecoveryRequired||targets.Count==0||targets.Count!=ids.Length||confirmed.Count!=expectedIds.Length||
            !targets.IsSubsetOf(confirmed)||targets.Contains(Guid.Empty))throw Changed();
        void Compare(){
            var rows=History();
            if(rows.Any(s=>s.Status=="active")||!confirmed.SetEquals(rows.Select(s=>s.Id))||
               !targets.SetEquals(ids)||!confirmed.SetEquals(expectedIds))throw Changed();
        }
        Compare();
        void Delete(){
            Compare();
            using var tx=db.BeginTransaction();using var cmd=db.CreateCommand();cmd.Transaction=tx;
            cmd.CommandText="DELETE FROM sessions WHERE id=$id AND status<>'active'";
            var key=cmd.Parameters.Add("$id",SqliteType.Text);
            foreach(var id in targets){key.Value=id.ToString();if(cmd.ExecuteNonQuery()!=1)throw Changed();}
            Commit(tx);
        }
        if(targets.Count==confirmed.Count){
            var archive=Before("delete",settings);
            ManagedFiles.WhileOwned(archive.Path,"before-delete",archive.Stamp,_=>Delete());
        }else Delete();
        return targets.Count;
    }
    public void Remove(Guid[] ids){
        var expected=History().Select(s=>s.Id).ToArray();
        Remove(ids,expected,ReadSettings(Settings)??throw new InvalidOperationException("現在の設定を指定して削除してください。"));
    }
    static byte[] Pack(byte[] image,byte[] settings){
        using var buffer=new MemoryStream();
        using(var archive=new ZipArchive(buffer,ZipArchiveMode.Create,true)){
            using(var output=archive.CreateEntry("sessions.sqlite3").Open())output.Write(image);
            using(var output=archive.CreateEntry("settings.json").Open())output.Write(settings);
        }
        var bytes=buffer.ToArray();
        var read=Unpack(bytes);
        if(!read.Image.AsSpan().SequenceEqual(image)||!read.Settings.AsSpan().SequenceEqual(settings))throw Bad();
        return bytes;
    }
    static readonly uint[] CrcTable=Enumerable.Range(0,256).Select(i=>{
        uint v=(uint)i;
        for(int bit=0;bit<8;bit++)v=(v>>1)^((v&1)==1?0xedb88320u:0u);
        return v;
    }).ToArray();
    static (byte[] Image,byte[] Settings,List<Checkpoint> Rows) Unpack(byte[] bytes){
        using var archive=new ZipArchive(new MemoryStream(bytes,false),ZipArchiveMode.Read);
        byte[] Entry(string name){
            if(archive.Entries.Count(e=>e.FullName==name)!=1)throw Bad();
            var entry=archive.GetEntry(name)!;
            if(entry.Length>Array.MaxLength)throw Bad();
            using var input=entry.Open();using var output=new MemoryStream();
            input.CopyTo(output);
            if(output.Length!=entry.Length)throw Bad();
            uint crc=uint.MaxValue;
            foreach(byte b in output.GetBuffer().AsSpan(0,(int)entry.Length))
                crc=(crc>>8)^CrcTable[(byte)(crc^b)];
            if(~crc!=entry.Crc32)throw Bad();
            return output.ToArray();
        }
        var image=Entry("sessions.sqlite3");var settings=Entry("settings.json");
        using var probe=OpenImage(image);Schema(probe);
        return (image,settings,Rows(probe));
    }
    public void Backup(string path,byte[] settings){
        var live=ManagedFiles.Inspect(database,DatabasePurpose)??throw FileGuard.Uncertain();
        if(live.Stamp!=databaseStamp)throw FileGuard.Uncertain();
        ManagedFiles.WriteNew(path,Pack(live.Bytes,settings));
    }
    public static void BackupReadOnly(string database,string path,byte[] settings)
        =>ManagedFiles.WriteNew(path,Pack(DiskImage(database),settings));
    sealed record Source(string Path,string Parent,FileGuard.Identity Id,string Hash,string Rows,string Settings);
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<List<Checkpoint>,Source> validated=new();
    static string RowHash(List<Checkpoint> rows)=>ManagedFiles.Digest(JsonSerializer.SerializeToUtf8Bytes(rows));
    public static (List<Checkpoint> Rows,byte[] Settings) ReadBackup(string path){
        path=FileGuard.Full(path);
        using var folder=new FileGuard(Path.GetDirectoryName(path)!);
        using var item=folder.Existing(path)??throw new FileNotFoundException();
        var bytes=item.Bytes();var data=Unpack(bytes);
        var rows=data.Rows;
        validated.Add(rows,new(path,folder.ParentId,item.Identity,ManagedFiles.Digest(bytes),RowHash(rows),ManagedFiles.Digest(data.Settings)));
        return (rows,data.Settings);
    }
    sealed record Rescue(string Path,ManagedFiles.Stamp Stamp);
    Rescue Before(string action,byte[] settings,Source? validatedSource=null){
        string? sourcePath=validatedSource?.Path;
        string purpose="before-"+action;
        var folder=ManagedFiles.EnsureDirectory(Path.Combine(root,"Backups"));
        string file=Path.Combine(folder,purpose+".zip");
        var current=ManagedFiles.Inspect(database,DatabasePurpose)??throw FileGuard.Uncertain();
        if(current.Stamp!=databaseStamp)throw FileGuard.Uncertain();
        var zip=Pack(current.Bytes,settings);
        using var sourceParent=sourcePath==null?null:new FileGuard(Path.GetDirectoryName(Path.GetFullPath(sourcePath))!);
        using var source=sourceParent?.Existing(sourcePath!);
        if(validatedSource!=null&&(source==null||sourceParent!.ParentId!=validatedSource.Parent||
           source.Identity!=validatedSource.Id||ManagedFiles.Digest(source.Bytes())!=validatedSource.Hash))throw FileGuard.Uncertain();
        ManagedFiles.Stamp? expected=null;
        try{
            if(source!=null&&StringComparer.OrdinalIgnoreCase.Equals(source.Location,file))throw FileGuard.Uncertain();
            expected=ManagedFiles.Inspect(file,purpose)?.Stamp;
            if(action=="restore"&&source==null&&expected!=null)throw FileGuard.Uncertain();
        }catch(Exception e)when(e is IOException or UnauthorizedAccessException){
            expected=null;
            file=Path.Combine(folder,purpose+"-"+Guid.NewGuid().ToString("N")+".zip");
        }
        // A conflicting file appearing after inspection can only make publication fail.
        var stamp=ManagedFiles.Publish(file,purpose,zip,expected);
        ManagedFiles.WhileOwned(file,purpose,stamp,s=>{if(!zip.AsSpan().SequenceEqual(s.Bytes))throw Bad();});
        return new(file,stamp);
    }
    // The serializer can otherwise silently materialize an absent value type as
    // zero (including an entire Income). Inspect the actual archive fields first.
    static void Required(JsonElement obj,params ReadOnlySpan<string> names){
        if(obj.ValueKind!=JsonValueKind.Object)throw Bad();
        foreach(var name in names)
            if(!obj.TryGetProperty(name,out var field)||field.ValueKind==JsonValueKind.Null)throw Bad();
    }
    static void IncomeFields(JsonElement income)=>
        Required(income,"Direct","Residual","Other","Spending","Negative");
    static void Movement(JsonElement obj){
        Required(obj,"Window");
        Required(obj.GetProperty("Window"),"From","Until","Source");
    }
    static void CheckFields(JsonElement fields){
        Required(fields,"Id","Version","Start","End","Threshold","Specification","Status","Total","Burst",
            "Normal","Bursts","Candidates","Conditions","MinuteIncome","BurstNs","NormalNs","Unknown","Edge",
            "Outside","UnknownNs","ReadErrors","Resets","IncomeRevision");
        foreach(string name in new[]{"Total","Burst","Normal","Unknown","Edge","Outside"})
            IncomeFields(fields.GetProperty(name));
        string spec=fields.GetProperty("Specification").GetString()??throw Bad();
        if(!ProductVersion.Supported(spec))throw Bad();
        bool current=ProductVersion.RequiresStrictArchive(spec);
        if(current)Required(fields.GetProperty("Conditions"),"Field","Tags","Notes");
        if(ProductVersion.HasKills(spec))Required(fields,"MesetaWarned","RareWarned");
        foreach(var burst in fields.GetProperty("Bursts").EnumerateArray()){
            Required(burst,"Id","Start","StartReason","Amount","KnownNs","Attributes");
            IncomeFields(burst.GetProperty("Amount"));
            var attributes=burst.GetProperty("Attributes");
            Required(attributes,"F","Encore","ClimaxSeen","Conflict");
            if(current)Required(attributes,"EncoreConflict");
            // A known zero and null have different meanings. Missing is never
            // accepted in versions which record a count.
            if(ProductVersion.HasKills(spec)&&!burst.TryGetProperty("EstimatedKills",out _))throw Bad();
        }
        if(ProductVersion.HasRewardGroups(spec)){
            Required(fields,"ExcludeStatistics","SmallResidualMinutes","Receipts","RewardSplits","RewardStatus");
            if(!fields.TryGetProperty("InitialIncomeSwitches",out _)||!fields.TryGetProperty("IncomeSwitches",out _))throw Bad();
        }
        if(!current)return;
        foreach(var candidate in fields.GetProperty("Candidates").EnumerateArray()){
            Required(candidate,"Original","Allocation");Movement(candidate);
        }
        foreach(var receipt in fields.GetProperty("Receipts").EnumerateArray()){
            Required(receipt,"Id","Amount","Route","Owner");Movement(receipt);
        }
        foreach(var split in fields.GetProperty("RewardSplits").EnumerateArray()){
            Required(split,"Id","Owner","Original","Reward","Remainder","State");Movement(split);
        }
        Required(fields.GetProperty("RewardStatus"),"Monitor","Errors","Invalid","Unmatched","Conflicts");
        if(fields.TryGetProperty("Edits",out var edits)&&edits.ValueKind!=JsonValueKind.Null)
            foreach(var edit in edits.EnumerateObject())Required(edit.Value,"Id","State","Amount","Memo","Created");
    }
    static readonly JsonSerializerOptions rowOptions=new(){RespectNullableAnnotations=true};
    static Checkpoint DecodeRow(string text){
        try{
            using var document=JsonDocument.Parse(text,new JsonDocumentOptions{AllowDuplicateProperties=false});
            CheckFields(document.RootElement);
            return document.RootElement.Deserialize<Checkpoint>(rowOptions)??throw Bad();
        }catch(Exception e)when(e is JsonException or InvalidOperationException or FormatException){throw Bad();}
    }
    static List<Checkpoint> Rows(SqliteConnection probe){
        var rows=new List<Checkpoint>();var ids=new HashSet<Guid>();
        using var check=probe.CreateCommand();
        check.CommandText="SELECT count(*) FROM sessions";long count=(long)check.ExecuteScalar()!;
        check.CommandText="SELECT id,start_ns,revision,status,payload FROM sessions";
        using var r=check.ExecuteReader();
        while(r.Read()){
            var row=DecodeRow(r.GetString(4));
            if(!Guid.TryParse(r.GetString(0),out var id)||id!=row.Id||!ids.Add(id)||
                row.Start!=r.GetInt64(1)||row.Version!=r.GetInt64(2)||row.Status!=r.GetString(3))throw Bad();
            Validate(row);
            if(row.Status=="active")row=Interrupt(row);
            rows.Add(row);
        }
        if(rows.Count!=count)throw Bad();
        return rows;
    }
    static InvalidDataException Bad()=>new("履歴のID・版・件数または必須データが不正です。復元を中止しました。");
    static bool Balanced(Checkpoint row){
        // Before corrections. Edge, Outside and SessionExtra belong to neither
        // side of the identity. Widen the sums to avoid accepting wraparound.
        var t=row.Total;var b=row.Burst;var n=row.Normal;var u=row.Unknown;
        return t.Direct==(Int128)b.Direct+n.Direct+u.Direct &&
               t.Residual==(Int128)b.Residual+n.Residual+u.Residual &&
               t.Other==(Int128)b.Other+n.Other+u.Other &&
               t.Spending==(Int128)b.Spending+n.Spending+u.Spending &&
               t.Negative==(Int128)b.Negative+n.Negative+u.Negative;
    }
    static void Validate(Checkpoint row){
        if(row==null||row.Id==Guid.Empty||row.Version<=0||row.Version==long.MaxValue||row.End<row.Start||
           row.Status is not ("active" or "complete" or "interrupted")||!ProductVersion.Supported(row.Specification)||
           row.Threshold<=0||row.BurstNs<0||row.NormalNs<0||row.Bursts==null||row.Candidates==null||row.Conditions==null||row.MinuteIncome==null||
           row.Conditions.Tags==null||row.Conditions.Field==null||row.Conditions.Notes==null||
           row.Receipts?.Any(x=>x==null)==true||row.RewardSplits?.Any(x=>x==null)==true||row.Candidates.Any(x=>x==null)||
           row.Bursts.Any(b=>b==null||b.Id<=0||b.StartReason==null||b.Attributes.F==null||b.Attributes.Encore==null||b.EstimatedKills<0)||
           row.Bursts.Select(b=>b.Id).Distinct().Count()!=row.Bursts.Length||
           ProductVersion.HasRewardGroups(row.Specification)&&(row.RewardStatus==null||row.RewardSplits==null||row.Receipts==null||row.SmallResidualMinutes==null))throw Bad();
        if(ProductVersion.RequiresStrictArchive(row.Specification) &&
           ((Int128)row.End-row.Start>long.MaxValue||row.BurstNs>row.Elapsed||!Balanced(row)))throw Bad();
        if(!ProductVersion.HasKills(row.Specification)&&(row.MesetaWarned||row.RareWarned||row.Bursts.Any(b=>b.EstimatedKills!=null)))throw Bad();
        _=IncomeCorrections.Project(row);
    }
    public void Replace(List<Checkpoint> rows){
        if(History().Count!=0)throw new InvalidOperationException("現在の履歴を退避してから復元してください。");
        ReplaceRows(rows);
    }
    void ReplaceRows(List<Checkpoint> rows){
        if(rows.Select(s=>s?.Id).Distinct().Count()!=rows.Count)throw Bad();
        foreach(var row in rows){Validate(row);if(row.Status=="active")throw Bad();}
        using var tx=db.BeginTransaction();using var clear=db.CreateCommand();clear.Transaction=tx;
        clear.CommandText="DELETE FROM sessions";clear.ExecuteNonQuery();
        foreach(var row in rows)if(Write(row,tx)!=1)throw Bad();
        clear.CommandText="SELECT count(*) FROM sessions";if((long)clear.ExecuteScalar()! != rows.Count)throw Bad();
        Commit(tx);
    }
}

using System.Text.Json;
using Microsoft.Data.Sqlite;
using Meseta.Measurement;
namespace Meseta.Storage;

public sealed partial class SessionStore:IDisposable
{
    private SqliteConnection db=null!;
    private readonly FileGuard.Item lease;
    readonly string root;
    static Checkpoint Interrupt(Checkpoint s)=>s with {Status="interrupted",Version=checked(s.Version+1),Current=null,Remaining=null,Bursts=s.Bursts.Select(b=>b.End.HasValue?b:b with {End=s.End,EndReason="process_interrupted"}).ToArray()};
    public SessionStore(string path)
    {
        database=FileGuard.Full(path);
        root=ManagedFiles.EnsureDirectory(Path.GetDirectoryName(database)!);
        lease=Lease(database);
        try
        {
            ManagedFiles.CheckDatabasePrior(database,DatabasePurpose);
            var image=LoadDatabase(database);
            databaseStamp=image?.Stamp;
            db=OpenImage(image?.Bytes);
            Schema(db);
            if(image!=null){saved=image.Bytes;_=Rows(db);}
            if(Path.GetFileName(database)=="sessions.sqlite3")Recover();
            if(databaseStamp==null)SaveImage(Image(db));
            using var tx=db.BeginTransaction();
            var active=Read("WHERE status='active'",tx);
            foreach(var s in active)if(Write(Interrupt(s),tx)!=1)throw Bad();
            if(active.Count!=0)Commit(tx);
        }catch{Dispose();throw;}
    }
    private int Write(Checkpoint s,SqliteTransaction tx)
    {
        Validate(s);
        using var cmd=db.CreateCommand();cmd.Transaction=tx;
        cmd.CommandText="""
        INSERT INTO sessions VALUES($id,$t,$r,$s,$p)
        ON CONFLICT(id) DO UPDATE SET revision=excluded.revision,status=excluded.status,payload=excluded.payload
        WHERE sessions.status='active' AND excluded.revision>sessions.revision
        """;
        cmd.Parameters.AddWithValue("$id",s.Id.ToString());cmd.Parameters.AddWithValue("$t",s.Start);
        cmd.Parameters.AddWithValue("$r",s.Version);cmd.Parameters.AddWithValue("$s",s.Status);
        cmd.Parameters.AddWithValue("$p",JsonSerializer.Serialize(s));return cmd.ExecuteNonQuery();
    }
    public void SaveFinal(Checkpoint s){
        using var tx=db.BeginTransaction();
        if(Write(s,tx)!=1){
            using var cmd=db.CreateCommand();cmd.Transaction=tx;
            cmd.CommandText="SELECT payload FROM sessions WHERE id=$id";cmd.Parameters.AddWithValue("$id",s.Id.ToString());
            if(!Equals(cmd.ExecuteScalar(),JsonSerializer.Serialize(s)))throw new InvalidOperationException("保存先の確定記録と一致しません。");
        }
        Commit(tx);
    }
    public void Save(Checkpoint s){using var tx=db.BeginTransaction();Write(s,tx);Commit(tx);}
    private List<Checkpoint> Read(string clause,SqliteTransaction? tx=null)
    {
        using var cmd=db.CreateCommand();cmd.Transaction=tx;cmd.CommandText="SELECT payload FROM sessions "+clause;
        using var r=cmd.ExecuteReader();List<Checkpoint> rows=[];
        while(r.Read())rows.Add(JsonSerializer.Deserialize<Checkpoint>(r.GetString(0))!);return rows;
    }
    public Checkpoint EditSaved(Guid id,Func<Checkpoint,Checkpoint> edit){
        using var tx=db.BeginTransaction();using var cmd=db.CreateCommand();cmd.Transaction=tx;
        cmd.Parameters.AddWithValue("$id",id.ToString());
        cmd.CommandText="SELECT payload FROM sessions WHERE id=$id AND status<>'active'";
        if(cmd.ExecuteScalar() is not string payload)throw new InvalidOperationException("保存済みセッションが見つかりません。");
        var old=JsonSerializer.Deserialize<Checkpoint>(payload)!;
        var updated=edit(old) with {Version=old.Version+1};
        // Historical alerts belong to the recorded run, including after a conditions edit.
        if(updated.Id!=old.Id||updated.Status!=old.Status||updated.Start!=old.Start||
           updated.Specification!=old.Specification||updated.MesetaWarned!=old.MesetaWarned||updated.RareWarned!=old.RareWarned)throw Bad();
        Validate(updated);
        cmd.CommandText="UPDATE sessions SET revision=$v,payload=$p WHERE id=$id AND revision=$old";
        cmd.Parameters.AddWithValue("$v",updated.Version);cmd.Parameters.AddWithValue("$p",JsonSerializer.Serialize(updated));cmd.Parameters.AddWithValue("$old",old.Version);
        if(cmd.ExecuteNonQuery()!=1)throw new InvalidOperationException("保存履歴が更新されました。");
        Commit(tx);return updated;
    }
    public List<Checkpoint> History()=>Read("ORDER BY start_ns DESC");
    public void Dispose(){db?.Dispose();lease.Dispose();}
}

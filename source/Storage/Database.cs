using System.Runtime.InteropServices;
using Microsoft.Data.Sqlite;
using SQLitePCL;
namespace Meseta.Storage;

public sealed partial class SessionStore
{
    const string DatabasePurpose="sessions.sqlite3";
    const string Table="CREATE TABLE sessions(id TEXT PRIMARY KEY,start_ns INTEGER NOT NULL,revision INTEGER NOT NULL,status TEXT NOT NULL,payload TEXT NOT NULL)";
    const string OrderIndex="CREATE INDEX session_time ON sessions(start_ns)";
    const long ApplicationId=0x4D425354; // MBST
    readonly string database;
    ManagedFiles.Stamp? databaseStamp;
    byte[] saved=[];
    static void Sidecars(string path){
        foreach(var ext in new[]{"-wal","-shm","-journal"}){
            var f=new FileInfo(path+ext);
            if(f.Exists||Directory.Exists(f.FullName)||f.LinkTarget!=null)
                throw new IOException("SQLite 付随ファイルが存在します。元の版を正常終了し、手動バックアップから復元してください。");
        }
    }
    static FileGuard.Item Lease(string path){
        var file=path+".lock";
        using var parent=new FileGuard(Path.GetDirectoryName(file)!);
        var item=parent.Existing(file);
        if(item==null){
            ManagedFiles.WriteNew(file,[]);
            item=parent.Existing(file)??throw FileGuard.Uncertain();
        }
        try{if(item.Bytes().Length!=0)throw FileGuard.Uncertain();return item;}
        catch{item.Dispose();throw;}
    }
    // SQLite sees only a memory database. Neither opening an untrusted image nor a
    // failed transaction can create, replay, truncate or remove on-disk sidecars.
    static SqliteConnection OpenImage(byte[]? bytes){
        var connection=new SqliteConnection("Data Source=:memory:;Pooling=False");
        try{
            connection.Open();
            using var cmd=connection.CreateCommand();
            cmd.CommandText="PRAGMA trusted_schema=OFF;PRAGMA temp_store=MEMORY;";
            cmd.ExecuteNonQuery();
            if(bytes==null){
                cmd.CommandText=$"{Table};{OrderIndex};PRAGMA user_version=1;PRAGMA application_id={ApplicationId};";
                cmd.ExecuteNonQuery();
            }else{
                if(bytes.Length<512||!bytes.AsSpan(0,16).SequenceEqual("SQLite format 3\0"u8)||
                    bytes[18] is not (1 or 2)||bytes[19]!=bytes[18])throw Bad();
                IntPtr p=raw.sqlite3_malloc64(bytes.Length);
                if(p==IntPtr.Zero)throw new OutOfMemoryException();
                Marshal.Copy(bytes,0,p,bytes.Length);
                // Completed legacy WAL databases may retain WAL format bits. Convert
                // only this private image. An outstanding disk WAL was refused above.
                Marshal.WriteByte(p,18,1);Marshal.WriteByte(p,19,1);
                const int FreeOnClose=1,Resizeable=2;
                if(raw.sqlite3_deserialize(connection.Handle!,"main",p,bytes.LongLength,bytes.LongLength,FreeOnClose|Resizeable)!=0)throw Bad();
            }
            return connection;
        }catch{connection.Dispose();throw;}
    }
    static byte[] Image(SqliteConnection db){
        var buffer=raw.sqlite3_serialize(db.Handle!,"main",out var length,0);
        if(buffer==IntPtr.Zero)throw new IOException("SQLite の保存用データを確保できません。");
        try{
            var data=new byte[checked((int)length)];
            Marshal.Copy(buffer,data,0,data.Length);
            return data;
        }finally{raw.sqlite3_free(buffer);}
    }
    static void Schema(SqliteConnection source,bool legacy=false){
        using var cmd=source.CreateCommand();
        cmd.CommandText="PRAGMA application_id";var app=(long)cmd.ExecuteScalar()!;
        if(app!=0&&(legacy||app!=ApplicationId))throw Bad();
        cmd.CommandText="PRAGMA user_version";if(!Equals(cmd.ExecuteScalar(),1L))throw Bad();
        cmd.CommandText="SELECT type,name,sql FROM sqlite_schema ORDER BY name";
        using(var r=cmd.ExecuteReader()){
            if(!r.Read()||r.GetString(0)!="index"||r.GetString(1)!="session_time"||r.GetString(2)!=OrderIndex||
               !r.Read()||r.GetString(0)!="table"||r.GetString(1)!="sessions"||r.GetString(2)!=Table||
               !r.Read()||r.GetString(0)!="index"||r.GetString(1)!="sqlite_autoindex_sessions_1"||!r.IsDBNull(2)||r.Read())throw Bad();
        }
        cmd.CommandText="PRAGMA integrity_check";if(!Equals(cmd.ExecuteScalar(),"ok"))throw Bad();
    }
    static ManagedFiles.Snapshot? LoadDatabase(string path){
        Sidecars(path);
        return ManagedFiles.Inspect(path,DatabasePurpose,bytes=>{
            using var legacy=OpenImage(bytes);Schema(legacy,true);_=Rows(legacy);
        });
    }
    static byte[] DiskImage(string path){
        var data=LoadDatabase(Path.GetFullPath(path))??throw new FileNotFoundException();
        using var check=OpenImage(data.Bytes);Schema(check);_=Rows(check);return data.Bytes;
    }
    Action<ManagedFiles.Stamp>? preparingImage;
    void SaveImage(byte[] image){
        Sidecars(database);
        databaseStamp=ManagedFiles.Publish(database,DatabasePurpose,image,databaseStamp,preparingImage);
        saved=image;
    }
    void Commit(SqliteTransaction tx){
        using(var cmd=db.CreateCommand()){
            cmd.Transaction=tx;cmd.CommandText=$"PRAGMA application_id={ApplicationId}";cmd.ExecuteNonQuery();
        }
        tx.Commit();
        try{SaveImage(Image(db));}
        catch{
            db.Dispose();
            try{db=OpenImage(saved);}catch{RecoveryRequired=true;throw;}
            throw;
        }
    }
}

using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
namespace Meseta.Storage;

// All destructive Windows operations act on handles, never on a pathname verified earlier.
// Keep each directory pinned from the drive down while opening the next component.
internal sealed class FileGuard : IDisposable
{
    const uint DirectoryFlag=0x02000000, NoFollow=0x00200000;
    const uint Read=0x80000000, Write=0x40000000, Delete=0x10000, WriteAttributes=0x100;
    // Only short name operations. No lock around file contents, flush or SQLite.
    static readonly object[] nameLocks=Enumerable.Range(0,64).Select(_=>new object()).ToArray();
    object NameLock=>nameLocks[(uint)StringComparer.Ordinal.GetHashCode(ParentId)%nameLocks.Length];
    readonly List<(string Path,SafeFileHandle Handle,string Id)> parents=[];
    internal readonly string Folder;
    internal string ParentId=>parents[^1].Id;
    internal static IOException Uncertain()=>new("管理情報、保存先、リンクまたはファイルの実体を確認できません。元のファイルを残し、保存先・競合を確認して再試行してください。");
    static IOException Failed(string operation,int code){
        var why=code switch{
            5=>"アクセスが拒否されました。",32 or 33=>"他の処理が使用中です。",
            80 or 183=>"同名の項目が存在します。",39 or 112=>"保存先の空き容量が不足しています。",
            _=>"保存先とファイルの状態を確認してください。"
        };
        return new IOException($"保存処理に失敗しました（{operation}、Win32={code}）。{why}",new Win32Exception(code));
    }

    [DllImport("kernel32.dll",CharSet=CharSet.Unicode,ExactSpelling=true,SetLastError=true)]
    static extern SafeFileHandle CreateFileW(string path,uint access,FileShare share,IntPtr security,uint disposition,uint flags,IntPtr template);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool GetFileInformationByHandle(SafeFileHandle h,out Info info);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool SetFileInformationByHandle(SafeFileHandle h,int kind,byte[] buffer,int length);
    [DllImport("kernel32.dll",SetLastError=true)]
    static extern bool SetFileTime(SafeFileHandle h,ref long created,IntPtr access,IntPtr write);
    [StructLayout(LayoutKind.Sequential,Pack=4)]
    struct Info
    {
        public FileAttributes Attributes;
        public long Created,Access,Written;
        public uint Volume,SizeHigh,SizeLow,Links,High,Low;
    }
    // Non-Windows regression runner. Require a real inode and birth time.
    [DllImport("libc",SetLastError=true)] static extern int statx(int fd,string path,int flags,uint mask,out LinuxStat info);
    [DllImport("libc",SetLastError=true)] static extern int open(string path,int flags);
    [StructLayout(LayoutKind.Explicit,Size=256)]
    struct LinuxStat
    {
        [FieldOffset(0)] public uint Mask;
        [FieldOffset(16)] public uint Links;
        [FieldOffset(28)] public ushort Mode;
        [FieldOffset(32)] public ulong Inode;
        [FieldOffset(80)] public long Birth;
        [FieldOffset(88)] public uint Nanos;
        [FieldOffset(136)] public ulong Device;
    }
    internal readonly record struct Identity(string Id,long Created){
        internal bool SameWindowsFile(Identity other)=>Id.AsSpan(0,24).SequenceEqual(other.Id.AsSpan(0,24));
    }
    static Identity Identify(SafeFileHandle handle,bool directory)
    {
        if(OperatingSystem.IsWindows()){
            if(!GetFileInformationByHandle(handle,out var info))throw Failed("実体確認",Marshal.GetLastPInvokeError());
            if(info.Attributes.HasFlag(FileAttributes.Directory)!=directory||
               (info.Attributes&(FileAttributes.ReparsePoint|FileAttributes.Device))!=0||
               !directory&&info.Links!=1 || (info.High|info.Low)==0)throw Uncertain();
            return new($"{info.Volume:x8}{info.High:x8}{info.Low:x8}-{info.Created:x}",info.Created);
        }
        if(statx(handle.DangerousGetHandle().ToInt32(),"",0x1000,0xfff,out var s)!=0)throw new IOException("statx",new Win32Exception(Marshal.GetLastPInvokeError()));
        return LinuxId(s,directory);
    }
    static Identity LinuxId(LinuxStat s,bool directory){
        if((s.Mask&0x800)==0||(s.Mode&0xf000)!=(directory?0x4000:0x8000)||!directory&&s.Links!=1)throw Uncertain();
        return new($"{s.Device:x}-{s.Inode:x}-{s.Birth:x}-{s.Nanos:x}",checked(s.Birth*10000000+s.Nanos/100));
    }
    static void CheckName(string name){
        if(string.IsNullOrEmpty(name)||name.EndsWith(' ')||name.EndsWith('.')||name.IndexOfAny([':', '/', '\\','\0'])>=0)throw Uncertain();
        var stem=name.Split('.')[0].TrimEnd(' ').ToUpperInvariant();
        if(stem is "CON" or "PRN" or "AUX" or "NUL" or "CONIN$" or "CONOUT$"||
            stem.Length==4 && (stem.StartsWith("COM")||stem.StartsWith("LPT")) && "0123456789¹²³".Contains(stem[3]))throw Uncertain();
    }
    internal static string Full(string path){
        var full=Path.GetFullPath(path);
        if(OperatingSystem.IsWindows()&&(full.StartsWith(@"\\")||full.Length<3||!char.IsAsciiLetter(full[0])||full[1]!=':'))throw Uncertain();
        CheckName(Path.GetFileName(full));return full;
    }
    internal FileGuard(string folder,bool create=false)
    {
        Folder=Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder));
        string current=Path.GetPathRoot(Folder)??throw Uncertain();
        if(OperatingSystem.IsWindows()&&(current.Length!=3||!char.IsAsciiLetter(current[0])||current[1]!=':'))throw Uncertain();
        try{
            Pin(current);
            foreach(string name in Folder[current.Length..].Split(Path.DirectorySeparatorChar,StringSplitOptions.RemoveEmptyEntries)){
                CheckName(name);current=Path.Combine(current,name);
                if(create&&!Directory.Exists(current)){
                    lock(NameLock){
                        using var guard=ProtectCreation();
                        Check();Directory.CreateDirectory(current);
                    }
                }
                Pin(current);
            }
        }catch{Dispose();throw;}
    }
    // The rename target is opened for FILE_ADD_FILE by Windows. Sharing only
    // reads on a long-lived pin prevents our own rename. Keep DELETE denied.
    static SafeFileHandle DirectoryHandle(string path,FileShare share){
        var h=CreateFileW(path,0x81,share,IntPtr.Zero,3,DirectoryFlag|NoFollow,IntPtr.Zero);
        int code=Marshal.GetLastPInvokeError();
        if(!h.IsInvalid)return h;
        h.Dispose();throw Failed("フォルダー確認",code);
    }
    // Exclude reparse point installation on an empty directory while creating
    // its first entry. This extra pin must be gone before same-directory rename.
    SafeFileHandle? ProtectCreation(){
        if(!OperatingSystem.IsWindows())return null;
        var h=DirectoryHandle(parents[^1].Path,FileShare.Read);
        try{
            if(Identify(h,true).Id!=ParentId)throw Uncertain();
            return h;
        }catch{h.Dispose();throw;}
    }
    void Pin(string path){
        var h=OperatingSystem.IsWindows()
            ?DirectoryHandle(path,FileShare.ReadWrite)
            :new SafeFileHandle((IntPtr)open(path,0x10000|0x20000|0x80000),true);
        try{
            if(h.IsInvalid)throw new IOException("open",new Win32Exception(Marshal.GetLastPInvokeError()));
            parents.Add((path,h,Identify(h,true).Id));
        }catch{h.Dispose();throw;}
    }
    internal void Check(){
        foreach(var (path,h,id) in parents){
            if(Identify(h,true).Id!=id)throw Uncertain();
            if(!OperatingSystem.IsWindows()&&(statx(-100,path,0x100,0xfff,out var s)!=0||LinuxId(s,true).Id!=id))throw Uncertain();
        }
    }
    internal string Local(string path){
        path=Full(path);
        if(Path.GetDirectoryName(path)!=Folder)throw Uncertain();
        return path;
    }
    public void Dispose(){foreach(var d in parents)d.Handle.Dispose();parents.Clear();}

    internal sealed class Item : IDisposable
    {
        readonly FileGuard parent;
        readonly SafeFileHandle handle;
        readonly FileStream stream;
        internal readonly Identity Identity;
        internal string Location {get;private set;}
        internal Item(FileGuard parent,string file,bool create=false,bool modify=false){
            this.parent=parent;
            Location=parent.Local(file);
            parent.Check();
            if(OperatingSystem.IsWindows()){
                int code;
                if(create){
                    lock(parent.NameLock){
                        using var guard=parent.ProtectCreation();
                        handle=CreateFileW(Location,Read|Write|Delete,FileShare.None,IntPtr.Zero,1,NoFollow,IntPtr.Zero);
                        code=Marshal.GetLastPInvokeError();
                    }
                }else{
                    handle=CreateFileW(Location,Read|(modify?Delete|WriteAttributes:0),FileShare.None,IntPtr.Zero,3,NoFollow,IntPtr.Zero);
                    code=Marshal.GetLastPInvokeError();
                }
                if(handle.IsInvalid){
                    handle.Dispose();
                    if(!create&&code==2)throw new FileNotFoundException();
                    throw Failed(create?"新規作成":"ファイルを開く",code);
                }
            }else{
                if(!create&&statx(-100,Location,0x100,0xfff,out var s)==0)_=LinuxId(s,false);
                handle=File.OpenHandle(Location,create?FileMode.CreateNew:FileMode.Open,create?FileAccess.ReadWrite:FileAccess.Read,FileShare.None);
            }
            try{
                Identity=Identify(handle,false);
                stream=new FileStream(handle,create?FileAccess.ReadWrite:FileAccess.Read);
                Check();
            }catch{handle.Dispose();throw;}
        }
        internal void Check(){
            parent.Check();
            if(Identify(handle,false)!=Identity)throw Uncertain();
            if(!OperatingSystem.IsWindows()&&(statx(-100,Location,0x100,0xfff,out var s)!=0||LinuxId(s,false)!=Identity))throw Uncertain();
        }
        internal long Length { get { Check();return stream.Length; } }
        internal byte[] Bytes(){
            Check();stream.Position=0;var data=new byte[checked((int)stream.Length)];
            stream.ReadExactly(data);Check();return data;
        }
        internal void Put(byte[] data){
            Check();stream.Write(data);stream.Flush(true);Check();
            if(!Bytes().AsSpan().SequenceEqual(data))throw Uncertain();
        }
        void Rename(string dest){
            // FILE_RENAME_INFO x64. No replace. Length excludes the trailing NUL.
            var bytes=Encoding.Unicode.GetBytes(dest);
            var info=new byte[checked(24+bytes.Length)];
            BitConverter.TryWriteBytes(info.AsSpan(16),bytes.Length);bytes.CopyTo(info,20);
            if(!SetFileInformationByHandle(handle,3,info,info.Length))
                throw Failed("同一フォルダー内の改名",Marshal.GetLastPInvokeError());
            Location=dest;
        }
        void CheckRenamed(){
            // NTFS name tunneling may copy an earlier creation time. Restore only
            // this verified file's own value via the still-exclusive handle.
            var after=Identify(handle,false);
            if(after!=Identity){
                if(!after.SameWindowsFile(Identity))throw Uncertain();
                long original=Identity.Created;
                if(!SetFileTime(handle,ref original,IntPtr.Zero,IntPtr.Zero))
                    throw Failed("作成日時の保持",Marshal.GetLastPInvokeError());
            }
            Check();
        }
        internal void MoveTo(string file){
            var dest=parent.Local(file);
            if(OperatingSystem.IsWindows()){
                lock(parent.NameLock){
                    Check();
                    var original=Location;
                    Rename(dest);
                    try{CheckRenamed();}
                    catch{
                        // Roll back by the same handle only. Never replace a competing file.
                        if(Identify(handle,false).SameWindowsFile(Identity)){
                            parent.Check();Rename(original);CheckRenamed();
                        }
                        throw;
                    }
                }
            }else{Check();File.Move(Location,dest,false);Location=dest;}
        }
        internal void Remove(){
            Check();
            if(OperatingSystem.IsWindows()){
                if(!SetFileInformationByHandle(handle,4,[1,0,0,0],4))throw Failed("管理ファイルの削除",Marshal.GetLastPInvokeError());
            }else File.Delete(Location);
        }
        internal void Cleanup(){try{Remove();}catch(IOException){}catch(UnauthorizedAccessException){}}
        public void Dispose()=>stream.Dispose();
    }
    internal Item? Existing(string file,bool modify=false){
        try{return new(this,file,modify:modify);}catch(FileNotFoundException){return null;}
    }
    internal Item Stage()=>new(this,Path.Combine(Folder,".mb-"+Guid.NewGuid().ToString("N")+".tmp"),create:true);
}

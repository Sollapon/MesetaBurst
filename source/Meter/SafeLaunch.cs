using System.IO;
using System.Text.Json;
using System.Windows;
using Microsoft.Win32;
using Meseta.Storage;
using Microsoft.Data.Sqlite;
namespace MesetaOverlayProbe;

internal static class SafeLaunch
{
    static string Db=>Path.Combine(Controller.Folder,"sessions.sqlite3");
    static string PathSettings=>Path.Combine(Controller.Folder,"settings.json");
    static T Worker<T>(Func<T> action)=>Task.Run(action).GetAwaiter().GetResult();
    internal static Preferences Decode(byte[] bytes){
        using var doc=JsonDocument.Parse(bytes);
        foreach(var k in new[]{"Visible","Colors","Fields","Scale","Rows","AutoBackup","Enabled","Prompt","Pinned","Left","Top","HistoryVisible"})
            if(!doc.RootElement.TryGetProperty(k,out var value)||value.ValueKind==JsonValueKind.Null)throw new InvalidDataException("設定項目が不足しています。");
        var p=JsonSerializer.Deserialize<Preferences>(bytes)??throw new InvalidDataException();
        if(p.Visible?.Length!=7 || !p.Visible.Any(x=>x) && (!p.HistoryVisible || p.Rows==0) ||
           p.Colors?.Length!=3 || p.Rows is <0 or >10 || p.Fields==null || p.Fields.Any(e=>e.Value==null)||
           !double.IsFinite(p.Scale)||p.Scale<=0||p.MainWidth is <=0||p.MainHeight is <=0)throw new InvalidDataException("設定値が不正です。");
        foreach(string color in p.Colors)
            if(string.IsNullOrWhiteSpace(color)||System.Windows.Media.ColorConverter.ConvertFromString(color) is not System.Windows.Media.Color)throw new InvalidDataException();
        return p;
    }
    static bool Ask(string message)=>Dialogs.Show(null,message,"MesetaBurst",MessageBoxButton.YesNo)==MessageBoxResult.Yes;
    // FileGuard wraps the Windows error in an IOException with the operation
    // name. FileStream writes can instead carry an HRESULT_FROM_WIN32.
    // Display the path here only; never pass it to the diagnostic log.
    internal static string? WriteFailure(Exception error,string target,string operation){
        if(error is DatabasePriorException prior){
            string paths=$"履歴DB：{target}\n更新用退避先：{prior.PriorPath}";
            string guidance="既存のファイルを保全し、競合を解消してから再起動してください。";
            if(WriteFailure(prior.InnerException!,paths,"退避先の確認") is string failure)
                return failure+"\n"+guidance;
            string reason=prior.InnerException switch{
                UnauthorizedAccessException=>"退避先のアクセス権を確認してください。",
                IOException {InnerException:System.ComponentModel.Win32Exception} io=>io.Message,
                _=>"履歴DBの退避先が競合しています。既存の項目が正規の退避であることを確認できません。"
            };
            return $"{reason}\n起動を中止します。\n{paths}\n{guidance}";
        }
        for(Exception? cause=error;cause!=null;cause=cause.InnerException){
            int code=cause switch{
                IOException {InnerException:System.ComponentModel.Win32Exception native}=>native.NativeErrorCode,
                IOException io when (uint)io.HResult>>16==0x8007=>io.HResult&0xffff,
                System.ComponentModel.Win32Exception native=>native.NativeErrorCode,
                _=>0
            };
            string? action=code switch{
                5=>"書き込み権限を確認し、書き込み可能で十分な空きのある場所へアプリ一式を移動してください。",
                39 or 112=>"空き容量を確保するか、書き込み可能で十分な空きのある場所へアプリ一式を移動してください。",
                32 or 33=>"ファイルを使用中のアプリや処理を確認し、終了後に再試行してください。",
                _=>null
            };
            if(action==null)continue;
            string detail=cause is IOException wrap && wrap.InnerException is System.ComponentModel.Win32Exception
                ?wrap.Message:operation;
            if(!detail.Contains($"Win32={code}",StringComparison.Ordinal))detail+=$"（Win32={code}）";
            return $"保存先を利用できないため起動を中止します。\n{target}\n{detail}\n{action}";
        }
        return null;
    }
    internal static string StartupMessage(DatabasePriorException conflict) =>
        WriteFailure(conflict, Db, "履歴の読込み・書込み") ?? conflict.Message;

    internal static Preferences? Prepare(){
        try{
            Worker(()=>{using var store=new SessionStore(Db);return true;});
        }catch(Exception ex)when(WriteFailure(ex,Db,"履歴の読込み・書込み") is string message){
            Dialogs.Show(message);return null;
        }catch(SqliteException ex)when(ex.SqliteErrorCode is 3 or 8 or 10 or 13 or 14){
            Dialogs.Show("SQLiteに書き込めません。空き容量とアクセス権を確認し、書き込み可能なフォルダーへアプリ一式を移動してください。\n"+Db);return null;
        }catch(UnauthorizedAccessException){
            Dialogs.Show("履歴またはロックファイルに書き込めません。書き込み可能な場所へアプリ一式を移動してください。\n"+Db);return null;
        }catch(Exception e){
            Dialogs.Show("履歴を開けません。競合、対応版、復元前の退避を確認してください。起動を中止します。\n"+Db+"\n"+e.Message);return null;
        }
        while(true){
            try{
                var bytes=SessionStore.ReadSettings(PathSettings,b=>{_=Decode(b);});
                return bytes==null?new Preferences():Decode(bytes);
            }catch(Exception){
                if(Ask("設定を読み込めません。元の設定を保護しています。読み込みを再試行しますか？\n「いいえ」で終了・復元・初期化を選べます。"))continue;
                if(!Ask("復元または設定初期化の操作へ進みますか？\n「いいえ」で設定を変更せず終了します。"))return null;
                try{
                    if(Ask("バックアップから全履歴と設定を置き換えますか？\n「いいえ」で設定初期化の確認に進みます。")){
                        var pick=new OpenFileDialog{Filter="MesetaBurst バックアップ|*.zip"};
                        if(pick.ShowDialog()!=true)return null;
                        string path=pick.FileName;
                        var b=Worker(()=>SessionStore.ReadBackup(path));_=Decode(b.Settings);
                        if(!Ask("履歴と設定をすべて置き換えます。よろしいですか？"))return null;
                        Worker(()=>{using var db=new SessionStore(Db);db.Restore(b.Rows,b.Settings,null,path);return true;});
                    }else{
                        if(!Ask("元の設定ファイルを退避し、設定を初期化しますか？ 履歴は保持します。"))return null;
                        var original=SessionStore.ReadSettings(PathSettings,b=>{_=Decode(b);})??throw new IOException();
                        ManagedFiles.WriteNew(PathSettings+"."+Guid.NewGuid().ToString("N")+".bak",original);
                        SessionStore.Atomic(PathSettings,JsonSerializer.SerializeToUtf8Bytes(new Preferences()));
                    }
                }catch(Exception ex){Dialogs.Show("復旧できません。保存先と退避を確認してください。由来不明の settings.json がある場合は原本を別に保管してから再起動してください。\n"+ex.Message);return null;}
            }
        }
    }
}

using Meseta.Measurement;
namespace MesetaOverlayProbe;

internal static class BurstLabels
{
    internal static string Kills(string specification,long? count)=>!ProductVersion.HasKills(specification)?"—":
        count is >=0?$"{count:N0}":"不明";
    internal static string Seconds(long ns)=>$"{ns/1e9:0.#}";
    internal static string Nominal(int? seconds)=>seconds switch {
        >0=>seconds.Value.ToString(),0=>"その他",_=>"推定不能"
    };
}

// List-only presentation. Export and overlay intentionally keep their own vocabulary.
internal static class ListParticipation
{
    internal const string Tip="PSEゲージが5で固定されているため、正確な終了時刻を判定できません。参考記録として収入を集計し、完全バーストの統計から除外します。";
    internal static bool Fixed(BurstRecord burst)=>burst.StartReason is "partial_fixed5" or "observed_fixed5";
    internal static string Label(Checkpoint s,BurstRecord b)=>Fixed(b)
        ? (s.Current==b.Id?"ゲージ5固定・進行中":"ゲージ5固定")
        : SessionExport.Participation(s,b);
}

internal readonly record struct FilterLabel(string Text,string? Icon,string Tip)
{
    internal static readonly string[] Titles=["期間","エリア","ランク","獲得N-メセタ","レアドロップ倍率","タグ"];
    internal static FilterLabel For(int index,string raw){
        string text=raw;string? icon=null;
        if(decimal.TryParse(raw,out var value)){
            if(index==2)text="R"+raw;
            if(index is 3 or 4){
                icon=index==3?"meseta_boost":"rare_boost";
                text=(value>=0?"+":"")+value.ToString("G29")+"%";
            }
        }
        return new(text,icon,Titles[index]+"　"+text);
    }
}

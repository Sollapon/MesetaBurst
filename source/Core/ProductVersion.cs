namespace Meseta.Measurement;
public static class ProductVersion {
    public const string Specification="1.89";
    public const string ExportSchema="1.77-preview.1";

    // Each supported format retains the checks from the preceding level.
    // Only the exact strings listed here are valid, including across gaps.
    private enum Format { Unknown, Basic, RewardGroups, CompleteTime, Kills, StrictArchive }
    private static Format FormatOf(string spec)=>spec switch {
        "1.57" or "1.62" or "1.63" or "1.64" or "1.65" or "1.67" or "1.68" => Format.Basic,
        "1.70" or "1.71" => Format.RewardGroups,
        "1.75" or "1.76" => Format.CompleteTime,
        "1.77" or "1.78" or "1.79" or "1.80" or "1.81" or "1.82" => Format.Kills,
        "1.83" or "1.84" or "1.85" or "1.86" or "1.87" or "1.88" or "1.89" => Format.StrictArchive,
        _ => Format.Unknown
    };
    public static bool Supported(string spec)=>FormatOf(spec)!=Format.Unknown;
    public static bool HasRewardGroups(string spec)=>FormatOf(spec)>=Format.RewardGroups;
    internal static bool RequiresCompleteTime(string spec)=>FormatOf(spec)>=Format.CompleteTime;
    public static bool HasKills(string spec)=>FormatOf(spec)>=Format.Kills;
    public static bool RequiresStrictArchive(string spec)=>FormatOf(spec)>=Format.StrictArchive;
}

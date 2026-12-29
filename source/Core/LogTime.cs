using System;
using System.Globalization;
namespace Meseta.Measurement;

public static class LogTime
{
    const long Second=1_000_000_000;
    public static bool Try(string text,TimeZoneInfo zone,out long ns,out bool ambiguous){
        ns=0;ambiguous=false;
        if(!DateTime.TryParseExact(text,"yyyy-MM-dd'T'HH:mm:ss",CultureInfo.InvariantCulture,DateTimeStyles.None,out var local)
            ||zone.IsInvalidTime(local))return false;
        ambiguous=zone.IsAmbiguousTime(local);
        // DateTime ticks fit before scaling. An entire half-open second must fit.
        long s=(local.Ticks-DateTime.UnixEpoch.Ticks-zone.GetUtcOffset(local).Ticks)/TimeSpan.TicksPerSecond;
        if(s<long.MinValue/Second||s>long.MaxValue/Second-1)return false;
        ns=s*Second;return true;
    }
}

using System;
using System.Numerics;
namespace Meseta.Measurement;

// Amounts and intervals are integral, including cohort sums (held as decimal).
// Keep the exact remainder through the final rounding decision.
public static class HourlyRate
{
    const long Hour=3_600_000_000_000;
    public static long? Rounded(decimal amount,decimal ns){
        if(ns<=0)return null;
        var numerator=(BigInteger)amount*Hour;
        var denominator=(BigInteger)ns;
        if(denominator<=0)return null;
        var whole=BigInteger.DivRem(numerator,denominator,out var remainder);
        int half=(BigInteger.Abs(remainder)*2).CompareTo(denominator);
        if(half>0 || half==0&&!whole.IsEven)whole+=numerator.Sign;
        return whole<long.MinValue || whole>long.MaxValue?null:(long)whole;
    }
    public static decimal? Raw(decimal amount,decimal ns){
        if(ns<1)return null;
        // Split before multiplication to avoid overflowing an intermediate decimal.
        decimal whole=decimal.Truncate(amount/ns);
        if(Math.Abs(whole)>long.MaxValue/Hour+1)return null;
        decimal part=amount%ns;
        decimal fraction=Math.Abs(part)<=decimal.MaxValue/Hour?part*Hour/ns:part/ns*Hour;
        decimal result=whole*Hour+fraction;
        return result<long.MinValue || result>long.MaxValue?null:result;
    }
    public static double? Stack(decimal? meseta,decimal? rare){
        if(meseta==null && rare==null)return null;
        return Math.Max(0,(double)(meseta??0))+Math.Max(0,(double)(rare??0));
    }
}

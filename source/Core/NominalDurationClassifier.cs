using System;
namespace Meseta.Measurement;

public static class NominalDurationClassifier
{
    public const int Other = 0;
    public const int Unknown = -1;
    private static readonly int[] KnownSeconds = [90,100,110];

    public static int? Classify(double? seconds) => Classify(seconds, KnownSeconds, 3);

    public static int? Classify(double? seconds, ReadOnlySpan<int> known, double? tolerance)
    {
        if (seconds is not double value || !double.IsFinite(value) || value <= 0) return Unknown;
        if (!tolerance.HasValue) return null;
        if (!double.IsFinite(tolerance.Value) || tolerance.Value < 0)
            throw new ArgumentOutOfRangeException(nameof(tolerance));
        int match = Other;
        foreach (int duration in known)
        {
            if (Math.Abs(value - duration) > tolerance.Value) continue;
            if (match != Other) return Unknown;
            match = duration;
        }
        return match;
    }
}

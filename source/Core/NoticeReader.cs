using System;

namespace Meseta.Measurement;

public enum NoticeKind { None, Start, Climax, Encore, FStart, FClimax, FEncore }

public readonly record struct NoticeObservation(bool Valid, NoticeKind Kind, double Score, double Margin);

// One reader per capture stream. A blank frame is distinct from a missing frame.
public sealed class NoticeReader
{
    private readonly RefinedNotice detector = new();
    private readonly PackedRgba packed = new();

    public NoticeObservation Observe(ReadOnlySpan<byte> rgba, int width, int height, int stride)
    {
        if (rgba.IsEmpty) return default;
        var pixels = packed.Get(rgba, width, height, stride);
        int kind = detector.Read(pixels, width, height, true, out double score, out double margin);
        return new(true, (NoticeKind)kind, score, margin);
    }
}

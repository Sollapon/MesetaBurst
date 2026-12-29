using System;
using System.Collections.Generic;

namespace Meseta.Measurement;

public readonly record struct GaugeRows(ulong Low, ulong Middle, ulong High)
{
    public bool IsLit(int y) => y switch
    {
        >= 0 and < 64 => (Low & (1UL << y)) != 0,
        < 128 and >= 64 => (Middle & (1UL << (y - 64))) != 0,
        < 180 and >= 128 => (High & (1UL << (y - 128))) != 0,
        _ => false
    };
}

public readonly record struct GaugeObservation(bool Valid, double Contrast, int Count, int Rainbow,
    int Top, int Bottom, GaugeRows Rows,int? Yellow=null)
{
    public bool Obscured { get; init; }
}

// Each capture stream owns a reader. Scratch buffers and interpolation plans are reused.
public sealed class GaugeReader
{
    private const int GaugeWidth = 165;
    private const int GaugeHeight = 180;
    private static readonly (int Start, int End)[] Stages =
        [(35, 48), (59, 72), (81, 98), (105, 122), (132, 155)];
    private static IEnumerable<(int X, int Y)> Points()
    {
        foreach (var (start, end) in Stages)
            for (int y = start; y < end; y++)
                for (int x = 124; x < 128; x++)
                    yield return (x, y);
    }

    private readonly SparseRgbaSampler sampler = new(GaugeWidth, GaugeHeight, Points);

    private readonly RefinedGauge detector = new();
    private readonly PackedRgba packed = new();
    private readonly byte[] samples = new byte[83 * 4 * 4];
    private byte[] corrected = [];

    private ReadOnlySpan<byte> Correct(ReadOnlySpan<byte> image, int w, int h, int dx, int dy, double gain)
    {
        if (dx == 0 && dy == 0 && gain == 1) return image;
        if (corrected.Length < image.Length) corrected = new byte[image.Length];
        int left = Math.Max(0, -dx), right = w - Math.Max(0, dx);
        for (int y = 0; y < h; y++)
        {
            var src = image.Slice(Math.Clamp(y + dy, 0, h - 1) * w * 4, w * 4);
            var dst = corrected.AsSpan(y * w * 4, w * 4);
            src.Slice((left + dx) * 4, (right - left) * 4).CopyTo(dst[(left * 4)..]);
            for (int x = 0; x < left; x++) src[..4].CopyTo(dst[(4 * x)..]);
            for (int x = right; x < w; x++) src[^4..].CopyTo(dst[(4 * x)..]);
        }
        if (gain != 1)
            for (int i = 0; i < image.Length; i += 4)
                for (int j = i; j < i + 3; j++)
                    corrected[j] = (byte)Math.Clamp((int)(gain * corrected[j] + .5), 0, 255);
        return corrected.AsSpan(0, image.Length);
    }

    public GaugeObservation Observe(ReadOnlySpan<byte> rgba, int width, int height, int stride)
    {
        if (rgba.IsEmpty) return default;
        var pixels = packed.Get(rgba, width, height, stride);
        int state = detector.Read(pixels, width, height, true, out int dx, out int dy, out double gain);
        if (state == 0) return default;
        var adjusted = Correct(pixels, width, height, dx, dy, gain);
        sampler.SamplePixels(adjusted, width, height, width * 4, samples);
        int offset = 0;
        int yellow=0;
        int count = 0, rainbow = 0, strict = 0, top = 0, bottom = 0;
        Span<ulong> rows = stackalloc ulong[3];
        rows.Clear();
        foreach (var (start, end) in Stages)
            for (int y = start; y < end; y++)
            {
                int lit = 0, colored = 0, strictPixels = 0, warm=0;
                for (int x = 0; x < 4; x++, offset += 4)
                {
                    int r = samples[offset], g = samples[offset + 1], b = samples[offset + 2];
                    int peak = Math.Max(r, Math.Max(g, b));
                    if(r>145 && g>120 && Math.Min(r,g)-b>35 && r>=g-20)warm++;
                    if (peak > 145) lit++;
                    if (peak > 150 && (b > r + 20 || r > g + 45))
                    {
                        colored++;
                        // Only red-dominant samples need the extra blue floor.
                        if (b > r + 20 || b > 125) strictPixels++;
                    }
                }
                if(warm>=3)yellow++;
                if (colored >= 3) rainbow++;
                if (strictPixels >= 3) strict++;
                if (lit < 3) continue;
                rows[y / 64] |= 1UL << (y % 64);
                count++;
                if (start == Stages[0].Start) top++;
                if (start == Stages[^1].Start) bottom++;
            }
        // G5 uses both counts from this observation only.
        int selected = rainbow >= 20 && strict >= 5 ? rainbow : strict;
        // The session alone may qualify observations during a flash.
        return new(state == 1, 0, count, selected, top, bottom, new(rows[0], rows[1], rows[2]), yellow)
            { Obscured = state == 2 };
    }
}

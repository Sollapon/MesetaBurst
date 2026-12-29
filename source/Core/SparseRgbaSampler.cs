using System;
using System.Collections.Generic;

namespace Meseta.Measurement;

internal sealed class SparseRgbaSampler(int targetWidth, int targetHeight, Func<IEnumerable<(int X, int Y)>> points)
{
    private readonly record struct Sample(int A, int B, int C, int D, double Fx, double Fy);
    private Sample[] plan = [];
    private (int Width, int Height, int Stride) dimensions;

    private void Prepare(int width, int height, int stride)
    {
        var samples = new List<Sample>();
        foreach (var (x, y) in points())
        {
            double sx = Math.Clamp((x + .5) * width / targetWidth - .5, 0, width - 1);
            double sy = Math.Clamp((y + .5) * height / targetHeight - .5, 0, height - 1);
            int left = (int)sx, top = (int)sy;
            int right = Math.Min(left + 1, width - 1), bottom = Math.Min(top + 1, height - 1);
            samples.Add(new(top * stride + left * 4, top * stride + right * 4,
                bottom * stride + left * 4, bottom * stride + right * 4, sx - left, sy - top));
        }
        plan = samples.ToArray();
        dimensions = (width, height, stride);
    }

    // Internal test entry also compares the exact sampled RGBA bytes against Go.
    internal void SamplePixels(ReadOnlySpan<byte> rgba, int width, int height, int stride, Span<byte> output)
    {
        if (width <= 0 || height <= 0 || stride < 4L * width ||
            (long)(height - 1) * stride + 4L * width > rgba.Length)
            throw new ArgumentException("Incomplete RGBA frame.");
        if (dimensions != (width, height, stride)) Prepare(width, height, stride);
        int offset = 0;
        bool identity = width == targetWidth && height == targetHeight;
        foreach (var p in plan)
        {
            if (identity)
                rgba.Slice(p.A, 4).CopyTo(output.Slice(offset, 4));
            else
                for (int k = 0; k < 4; k++)
                {
                    double upper = (1 - p.Fx) * rgba[p.A + k] + p.Fx * rgba[p.B + k];
                    double lower = (1 - p.Fx) * rgba[p.C + k] + p.Fx * rgba[p.D + k];
                    output[offset + k] = (byte)Math.Round((1 - p.Fy) * upper + p.Fy * lower,
                        MidpointRounding.AwayFromZero);
                }
            offset += 4;
        }
    }

}

using System;

namespace Meseta.Measurement;

// WGC supplies tightly packed rows. A padded input is copied into reusable storage.
internal sealed class PackedRgba
{
    private byte[] buffer = [];
    public ReadOnlySpan<byte> Get(ReadOnlySpan<byte> input, int width, int height, int stride)
    {
        if (width <= 0 || height <= 0 || stride < 4L * width ||
            (long)(height - 1) * stride + 4L * width > input.Length)
            throw new ArgumentException("Incomplete RGBA frame.");
        int size = width * 4, length = size * height;
        if (size == stride) return input[..length];
        if (buffer.Length < length) buffer = new byte[length];
        for (int i = 0; i < height; i++)
            input.Slice(i * stride, size).CopyTo(buffer.AsSpan(i * size, size));
        return buffer.AsSpan(0, length);
    }
}

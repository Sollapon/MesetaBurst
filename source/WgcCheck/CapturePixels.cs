using System.Globalization;
using System.Runtime.InteropServices;

namespace MesetaOverlayProbe;

internal readonly record struct CaptureRegion(int X, int Y, int Width, int Height)
{
    internal int Bytes => checked(Width * Height * 4);

    internal bool Fits(int width, int height) => X >= 0 && Y >= 0 && Width > 0 && Height > 0
        && X <= width && Y <= height && Width <= width - X && Height <= height - Y;

    internal static bool TryParse(string text, out CaptureRegion region)
    {
        region = default;
        string[] values = text.Split([',', ' ', '\t'], StringSplitOptions.RemoveEmptyEntries);
        if (values.Length != 4)
            return false;

        Span<int> numbers = stackalloc int[4];
        for (int index = 0; index < values.Length; index++)
        {
            if (!int.TryParse(values[index], NumberStyles.Integer, CultureInfo.InvariantCulture, out numbers[index]))
                return false;
        }

        region = new CaptureRegion(numbers[0], numbers[1], numbers[2], numbers[3]);
        return region.Fits(16_384, 16_384);
    }
}

internal static class CapturePixels
{
    internal static void ToOpaqueRgba(ReadOnlySpan<byte> bgra, Span<byte> rgba)
    {
        ReadOnlySpan<uint> input = MemoryMarshal.Cast<byte, uint>(bgra);
        Span<uint> output = MemoryMarshal.Cast<byte, uint>(rgba);
        for (int index = 0; index < input.Length; index++)
        {
            uint pixel = input[index];
            output[index] = (pixel & 0x0000ff00u) | ((pixel & 0xffu) << 16)
                | ((pixel >> 16) & 0xffu) | 0xff000000u;
        }
    }

    internal static void CropRgba(ReadOnlySpan<byte> frame, int frameWidth, CaptureRegion region, Span<byte> output)
    {
        int rowBytes = region.Width * 4;
        for (int y = 0; y < region.Height; y++)
        {
            int source = ((region.Y + y) * frameWidth + region.X) * 4;
            frame.Slice(source, rowBytes).CopyTo(output.Slice(y * rowBytes, rowBytes));
        }
    }

    internal static bool HasColor(ReadOnlySpan<byte> rgba)
    {
        foreach (uint pixel in MemoryMarshal.Cast<byte, uint>(rgba))
        {
            if ((pixel & 0x00ffffffu) != 0)
                return true;
        }
        return false;
    }
}

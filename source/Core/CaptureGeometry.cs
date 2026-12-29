using System;
using System.Drawing;

namespace Meseta.Measurement;

public readonly record struct ClientFrame(Rectangle Client, string Origin);
public readonly record struct CaptureRegions(Rectangle Gauge, Rectangle Notice);

public static class CaptureGeometry
{
    public static ClientFrame? Resolve(Size frame, Rectangle client, Rectangle dwm, Rectangle window)
    {
        if (frame.Width <= 0 || frame.Height <= 0 || client.Width <= 0 || client.Height <= 0)
            return null;

        foreach (var (bounds, origin) in new[] { (dwm, "dwm"), (window, "window"), (client, "client") })
        {
            if (bounds.Size == frame && bounds.Contains(client))
                return new ClientFrame(new Rectangle(client.X - bounds.X, client.Y - bounds.Y,
                    client.Width, client.Height), origin);
        }
        return null;
    }

    public static CaptureRegions? Regions(Rectangle client)
    {
        if (client.Width < 640 || client.Height < 360)
            return null;

        double scale = Math.Min(client.Width / 2560d, client.Height / 1440d);
        double center = client.Width / 2d;
        static int Round(double value) => (int)Math.Round(value, MidpointRounding.AwayFromZero);
        Rectangle Region(double left, double top, double right, double bottom) =>
            Rectangle.FromLTRB(client.X + Round(left), client.Y + Round(top),
                client.X + Round(right), client.Y + Round(bottom));

        return new CaptureRegions(Region(180 * scale, 0, 345 * scale, 180 * scale),
            Region(center - 400 * scale, 320 * scale, center + 400 * scale, 460 * scale));
    }
}

using System.Runtime.InteropServices;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Media.Imaging;
using Avalonia.Platform;

namespace AmbientBrightness.UI;

internal static class TrayIconFactory
{
    public static WriteableBitmap CreateSunBitmap(byte r, byte g, byte b)
    {
        const int size = 32;
        var bmp = new WriteableBitmap(
            new PixelSize(size, size),
            new Vector(96, 96),
            PixelFormat.Bgra8888,
            AlphaFormat.Unpremul);

        var pixels = new byte[size * size * 4];
        const double cx = 15.5, cy = 15.5;

        for (int y = 0; y < size; y++)
        {
            for (int x = 0; x < size; x++)
            {
                double dx = x - cx, dy = y - cy;
                double dist = Math.Sqrt(dx * dx + dy * dy);
                double alpha = 0;

                // Środkowe kółko (promień ~7 px)
                if (dist <= 7.2)
                    alpha = Math.Clamp((7.2 - dist) / 1.0, 0, 1);

                // 8 promieni
                if (dist is >= 9.2 and <= 15.0)
                {
                    for (int i = 0; i < 8; i++)
                    {
                        double a = i * Math.PI / 4.0;
                        double ux = Math.Cos(a), uy = Math.Sin(a);
                        double proj = dx * ux + dy * uy;
                        if (proj < 9.5 || proj > 14.5) continue;
                        double perp = Math.Abs(dx * -uy + dy * ux);
                        if (perp <= 1.8)
                            alpha = Math.Max(alpha, Math.Clamp((1.8 - perp) / 0.8, 0, 1));
                    }
                }

                if (alpha <= 0) continue;
                int idx = (y * size + x) * 4;
                pixels[idx + 0] = b;
                pixels[idx + 1] = g;
                pixels[idx + 2] = r;
                pixels[idx + 3] = (byte)Math.Round(alpha * 255);
            }
        }

        using (var fb = bmp.Lock())
            Marshal.Copy(pixels, 0, fb.Address, pixels.Length);

        return bmp;
    }

    public static WindowIcon CreateSun(byte r, byte g, byte b) => new(CreateSunBitmap(r, g, b));

    public static WindowIcon Gold() => CreateSun(255, 215, 0);
    public static WindowIcon Orange() => CreateSun(255, 95, 0);
    public static WindowIcon Red() => CreateSun(225, 50, 50);
    public static Bitmap RedBitmap() => CreateSunBitmap(225, 50, 50);
    public static WindowIcon Gray() => CreateSun(150, 150, 150);
}

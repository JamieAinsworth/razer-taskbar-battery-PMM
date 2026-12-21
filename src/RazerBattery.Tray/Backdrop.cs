using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace RazerBattery.Tray;

/// <summary>
/// Frosted-glass backdrop: a gaussian-like blur of the screen behind the window, captured once when it opens.
/// Works with Windows "Transparency effects" off, where the system acrylic would render as a flat colour.
/// </summary>
internal static class Backdrop
{
    private const int Down = 4; // blur at 1/4 resolution: cheap and smooth

    public const int DarkTintGray = 20, DarkTargetGray = 60, LightTintGray = 243, LightTargetGray = 236;

    /// <summary>Tint alpha needed so text keeps 4.5:1 contrast: judged on the brightest 10% of a dark-mode backdrop or the darkest 10% in light mode.</summary>
    public static int TintAlpha(Bitmap backdrop, bool dark, int baseAlpha)
    {
        var lum = new List<double>();
        for (var y = 2; y < backdrop.Height; y += Math.Max(1, backdrop.Height / 12))
            for (var x = 2; x < backdrop.Width; x += Math.Max(1, backdrop.Width / 12))
            {
                var c = backdrop.GetPixel(x, y);
                lum.Add(0.2126 * c.R + 0.7152 * c.G + 0.0722 * c.B);
            }
        if (lum.Count == 0) return baseAlpha;
        lum.Sort();
        var l = lum[Math.Clamp((int)(lum.Count * (dark ? 0.9 : 0.1)), 0, lum.Count - 1)];
        return RazerBattery.Core.GlassContrast.RequiredAlpha(l, dark ? DarkTintGray : LightTintGray, dark ? DarkTargetGray : LightTargetGray, baseAlpha);
    }

    /// <summary>Returns the blurred screen content under <paramref name="area"/>, or null if the capture fails.</summary>
    public static Bitmap? Capture(Rectangle area, Rectangle monitor, int pad, float sigmaPx)
    {
        try
        {
            var src = Rectangle.Intersect(Rectangle.Inflate(area, pad, pad), monitor);
            using var shot = new Bitmap(src.Width, src.Height, PixelFormat.Format32bppRgb);
            using (var g = Graphics.FromImage(shot)) g.CopyFromScreen(src.Location, Point.Empty, src.Size);

            var w = Math.Max(1, src.Width / Down);
            var h = Math.Max(1, src.Height / Down);
            using var small = new Bitmap(w, h, PixelFormat.Format32bppRgb);
            using (var g = Graphics.FromImage(small))
            {
                g.InterpolationMode = InterpolationMode.HighQualityBilinear;
                g.DrawImage(shot, new Rectangle(0, 0, w, h));
            }
            BoxBlur(small, Math.Max(1, (int)Math.Round(sigmaPx / Down * 1.1)), 3);

            var result = new Bitmap(area.Width, area.Height, PixelFormat.Format32bppRgb);
            using var rg = Graphics.FromImage(result);
            rg.InterpolationMode = InterpolationMode.HighQualityBilinear;
            rg.PixelOffsetMode = PixelOffsetMode.Half;
            var scaleX = (float)src.Width / w;
            var scaleY = (float)src.Height / h;
            var dest = new RectangleF(src.X - area.X, src.Y - area.Y, w * scaleX, h * scaleY);
            rg.DrawImage(small, dest);
            return result;
        }
        catch { return null; }
    }

    private static void BoxBlur(Bitmap bmp, int radius, int passes)
    {
        var rect = new Rectangle(0, 0, bmp.Width, bmp.Height);
        var data = bmp.LockBits(rect, ImageLockMode.ReadWrite, PixelFormat.Format32bppRgb);
        try
        {
            var stride = data.Stride;
            var bytes = new byte[stride * bmp.Height];
            System.Runtime.InteropServices.Marshal.Copy(data.Scan0, bytes, 0, bytes.Length);
            var tmp = new byte[bytes.Length];
            for (var i = 0; i < passes; i++)
            {
                Pass(bytes, tmp, bmp.Width, bmp.Height, stride, radius, horizontal: true);
                Pass(tmp, bytes, bmp.Width, bmp.Height, stride, radius, horizontal: false);
            }
            System.Runtime.InteropServices.Marshal.Copy(bytes, 0, data.Scan0, bytes.Length);
        }
        finally { bmp.UnlockBits(data); }
    }

    // Sliding-window average with clamped edges, per colour channel.
    private static void Pass(byte[] src, byte[] dst, int w, int h, int stride, int r, bool horizontal)
    {
        var lines = horizontal ? h : w;
        var len = horizontal ? w : h;
        var step = horizontal ? 4 : stride;
        var lineStep = horizontal ? stride : 4;
        var window = 2 * r + 1;
        for (var line = 0; line < lines; line++)
        for (var c = 0; c < 3; c++)
        {
            var o = line * lineStep + c;
            int Px(int i) => src[o + Math.Clamp(i, 0, len - 1) * step];
            var sum = 0;
            for (var i = -r; i <= r; i++) sum += Px(i);
            for (var i = 0; i < len; i++)
            {
                dst[o + i * step] = (byte)(sum / window);
                sum += Px(i + r + 1) - Px(i - r);
            }
        }
    }
}
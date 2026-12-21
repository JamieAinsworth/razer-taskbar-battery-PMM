namespace RazerBattery.Core;

/// <summary>Contrast maths for the frosted-glass windows: how opaque the tint must be over a given backdrop.</summary>
public static class GlassContrast
{
    public const int MaxAlpha = 250;

    /// <summary>
    /// Tint alpha (0-255) so the blended background reaches <paramref name="targetGray"/> or better: at most it for a dark
    /// tint, at least it for a light tint. <paramref name="backdropGray"/> is the worst-case backdrop brightness (0-255).
    /// </summary>
    public static int RequiredAlpha(double backdropGray, int tintGray, int targetGray, int baseAlpha)
    {
        var dark = tintGray < 128;
        double a;
        if (dark) a = backdropGray <= targetGray ? 0 : (backdropGray - targetGray) / (backdropGray - tintGray);
        else a = backdropGray >= targetGray ? 0 : (targetGray - backdropGray) / (tintGray - backdropGray);
        return Math.Clamp((int)Math.Ceiling(a * 255), baseAlpha, MaxAlpha);
    }

    /// <summary>Gray value after blending the tint over the backdrop.</summary>
    public static double Blend(double backdropGray, int tintGray, int alpha) => backdropGray + (tintGray - backdropGray) * alpha / 255.0;

    public static double Luminance(int r, int g, int b)
    {
        static double Lin(int c) { var v = c / 255.0; return v <= 0.03928 ? v / 12.92 : Math.Pow((v + 0.055) / 1.055, 2.4); }
        return 0.2126 * Lin(r) + 0.7152 * Lin(g) + 0.0722 * Lin(b);
    }

    public static double Ratio((int r, int g, int b) fg, int bgGray)
    {
        var a = Luminance(fg.r, fg.g, fg.b);
        var b = Luminance(bgGray, bgGray, bgGray);
        return (Math.Max(a, b) + 0.05) / (Math.Min(a, b) + 0.05);
    }
}
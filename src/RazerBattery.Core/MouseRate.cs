namespace RazerBattery.Core;

/// <summary>Use <see cref="Hz"/> as the mouse polling rate while a process matching <see cref="Process"/> is focused.</summary>
public sealed class MouseRateRule
{
    /// <summary>Executable name without path, e.g. "VALORANT-Win64-Shipping" or "cs2.exe". Case-insensitive; ".exe" optional; "*" wildcards allowed.</summary>
    public string Process { get; set; } = "";
    public int Hz { get; set; } = 8000;
}

public static class MouseRates
{
    /// <summary>Report rates and their Razer V4 codes (from OpenMouse's protocol package).</summary>
    public static readonly IReadOnlyDictionary<int, byte> Codes = new Dictionary<int, byte>
    {
        [125] = 0x40, [500] = 0x10, [1000] = 0x08, [2000] = 0x04, [4000] = 0x02, [8000] = 0x01,
    };

    /// <summary>Rates offered in the tray menu.</summary>
    public static readonly int[] MenuRates = { 1000, 2000, 4000, 8000 };

    public static bool IsSupported(int hz) => Codes.ContainsKey(hz);

    public static int? FromCode(byte code) =>
        Codes.Where(kv => kv.Value == code).Select(kv => (int?)kv.Key).FirstOrDefault();

    public static bool Matches(string pattern, string processName)
    {
        static string Norm(string s)
        {
            s = s.Trim();
            return s.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? s[..^4] : s;
        }
        var p = Norm(pattern);
        var n = Norm(processName);
        if (p.Length == 0) return false;
        if (!p.Contains('*')) return string.Equals(p, n, StringComparison.OrdinalIgnoreCase);
        var parts = p.Split('*');
        var pos = 0;
        for (var i = 0; i < parts.Length; i++)
        {
            if (parts[i].Length == 0) continue;
            var idx = n.IndexOf(parts[i], pos, StringComparison.OrdinalIgnoreCase);
            if (idx < 0 || (i == 0 && idx != 0)) return false;
            pos = idx + parts[i].Length;
        }
        return parts[^1].Length == 0 || n.EndsWith(parts[^1], StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Rate wanted for the focused process: first matching valid rule, else the default (null = leave as is).</summary>
    public static int? Resolve(AppSettings settings, string? focusedProcess)
    {
        if (!string.IsNullOrWhiteSpace(focusedProcess))
        {
            var rule = settings.MouseRateRules.FirstOrDefault(r => IsSupported(r.Hz) && Matches(r.Process, focusedProcess));
            if (rule is not null) return rule.Hz;
        }
        return settings.MousePollingHz is { } d && IsSupported(d) ? d : null;
    }
}

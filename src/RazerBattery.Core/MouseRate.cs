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

    /// <summary>Process name as stored in rules: trimmed, without ".exe".</summary>
    public static string NormalizeName(string process)
    {
        var p = process.Trim();
        return p.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? p[..^4] : p;
    }

    /// <summary>Adds a rule for the process, or updates the rate if the same process already has one.</summary>
    public static void AddOrUpdateRule(AppSettings settings, string process, int hz)
    {
        var name = NormalizeName(process);
        if (name.Length == 0) throw new ArgumentException("Process name is empty.", nameof(process));
        if (!IsSupported(hz)) throw new ArgumentOutOfRangeException(nameof(hz));
        var existing = settings.MouseRateRules.FirstOrDefault(r =>
            string.Equals(NormalizeName(r.Process), name, StringComparison.OrdinalIgnoreCase));
        if (existing is null) settings.MouseRateRules.Add(new MouseRateRule { Process = name, Hz = hz });
        else existing.Hz = hz;
    }

    public static bool RemoveRule(AppSettings settings, string process) =>
        settings.MouseRateRules.RemoveAll(r =>
            string.Equals(NormalizeName(r.Process), NormalizeName(process), StringComparison.OrdinalIgnoreCase)) > 0;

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

    /// <summary>Rate from a matching per-game rule only (ignores the default).</summary>
    public static int? ResolveRule(AppSettings settings, string? focusedProcess)
    {
        if (string.IsNullOrWhiteSpace(focusedProcess)) return null;
        return settings.MouseRateRules.FirstOrDefault(r => IsSupported(r.Hz) && Matches(r.Process, focusedProcess))?.Hz;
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

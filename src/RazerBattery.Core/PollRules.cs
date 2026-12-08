namespace RazerBattery.Core;

/// <summary>Poll every <see cref="PollSeconds"/> while a process matching <see cref="Process"/> is focused.</summary>
public sealed class PollRule
{
    /// <summary>Executable name without path, e.g. "VALORANT-Win64-Shipping" or "cs2.exe". Case-insensitive; ".exe" optional; "*" wildcards allowed.</summary>
    public string Process { get; set; } = "";
    public int PollSeconds { get; set; } = 300;
}

public static class PollIntervals
{
    public const int MinSeconds = 5;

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

    /// <summary>Interval for the focused process: first matching rule, else the default; never below the minimum.</summary>
    public static TimeSpan Resolve(AppSettings settings, string? focusedProcess)
    {
        var seconds = settings.PollSeconds;
        if (!string.IsNullOrWhiteSpace(focusedProcess))
        {
            var rule = settings.PollRules.FirstOrDefault(r => Matches(r.Process, focusedProcess));
            if (rule is not null) seconds = rule.PollSeconds;
        }
        return TimeSpan.FromSeconds(Math.Max(MinSeconds, seconds));
    }
}

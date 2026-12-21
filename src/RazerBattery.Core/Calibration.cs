using System.Text.Json;
using System.Text.Json.Serialization;

namespace RazerBattery.Core;

/// <summary>User-tunable settings, stored as settings.json next to the executable.</summary>
public sealed class AppSettings
{
    /// <summary>Capacity of the stock cell the firmware's percentage was designed around (mAh).</summary>
    public double StockCapacityMah { get; set; } = 320;

    /// <summary>Capacity of the cell fitted in the mod (mAh).</summary>
    public double ModCapacityMah { get; set; } = 150;

    /// <summary>"Mod" (default) applies the calibration below; "Stock" shows the mouse's reported % unchanged.</summary>
    public string BatteryProfile { get; set; } = "Mod";

    /// <summary>True when no remapping should happen: profile is Stock, or the mod cell is the stock capacity.</summary>
    public bool IsStockProfile =>
        string.Equals(BatteryProfile, "Stock", StringComparison.OrdinalIgnoreCase) || ModCapacityMah == StockCapacityMah;

    /// <summary>Reported % the mouse shows when this cell is fully charged; that reading is shown as 100%.</summary>
    public double FullAtReportedPercent { get; set; } = 100;

    /// <summary>
    /// When true (opt-in), the mouse's percentage is treated as drained against the stock capacity, so each point lost
    /// is scaled up by stock/mod: shown = 100 - (100 - reported) * stock / mod, floored at 0.
    /// </summary>
    public bool ScaleToCapacity { get; set; } = false;

    /// <summary>
    /// Optional extra piecewise-linear remap of [percent, displayed%] points applied after capacity scaling,
    /// sorted by percent. Default: 0% at or below 8% reported (a small cell sags under load), linear to 100%. If scaling is off and this is empty, a reserve is derived from capacities.
    /// </summary>
    public List<double[]>? Curve { get; set; } = new() { new[] { 0.0, 0.0 }, new[] { 8.0, 0.0 }, new[] { 100.0, 100.0 } };

    /// <summary>Show a notification once when the battery finishes charging.</summary>
    public bool NotifyWhenFull { get; set; } = true;

    /// <summary>Exponential smoothing factor 0..1 (1 = no smoothing).</summary>
    public double SmoothingAlpha { get; set; } = 0.5;

    /// <summary>Hours the stock-capacity battery lasts from 100% to 0%. 0 disables the time estimate.</summary>
    public double StockRuntimeHours { get; set; } = 0;

    /// <summary>How often the battery is read, in seconds (minimum 5).</summary>
    public int PollSeconds { get; set; } = 60;

    /// <summary>Battery read interval while a game with a polling-rate rule is focused (0 = same as PollSeconds).</summary>
    public int GamePollSeconds { get; set; } = 300;

    /// <summary>Mouse report rate (Hz) used when no rule matches the focused app. Null = restore whatever the mouse had at startup.</summary>
    public int? MousePollingHz { get; set; }

    /// <summary>Per-application mouse polling rates; the first rule matching the focused process wins.</summary>
    public List<MouseRateRule> MouseRateRules { get; set; } = new();

    /// <summary>Gap (px at 100% scaling) between the flyout and the bottom of the screen, so it clears an auto-hidden taskbar.</summary>
    public int FlyoutBottomMargin { get; set; } = 60;

    public bool LogCsv { get; set; } = false;

    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = true,
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true,
    };

    public static AppSettings Load(string path)
    {
        if (!File.Exists(path))
        {
            var created = new AppSettings();
            created.Save(path);
            return created;
        }
        var settings = JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(path), Json) ?? new AppSettings();
        settings.Validate();
        return settings;
    }

    /// <summary>Rejects nulls the JSON binder lets through, so a bad edit never replaces working settings.</summary>
    public void Validate()
    {
        if (MouseRateRules is null || MouseRateRules.Any(r => r is null || r.Process is null))
            throw new InvalidDataException("MouseRateRules must be a list of { Process, Hz } objects (no nulls).");
        if (Curve is not null && Curve.Any(p => p is null))
            throw new InvalidDataException("Curve must be a list of [percent, displayed] pairs (no nulls).");
    }

    public void Save(string path) => File.WriteAllText(path, JsonSerializer.Serialize(this, Json));
}

public sealed record CalibratedBattery(double RawPercent, double Percent, bool Charging, TimeSpan? Remaining)
{
    /// <summary>Secondary line: raw mouse %, charging state, runtime estimate.</summary>
    public string Detail() =>
        $"mouse reports {RawPercent:0}%"
        + (Charging ? ", charging" : "")
        + (Remaining is { } r ? $", ~{(int)r.TotalHours}h {r.Minutes}m left" : "");
}

/// <summary>
/// Maps the mouse-reported percentage to one representative of the smaller cell.
/// The mouse exposes no voltage, so this works on the reported percentage only.
/// </summary>
public sealed class BatteryCalibrator
{
    private readonly AppSettings _s;
    private double? _smoothed;
    private double? _last;

    public BatteryCalibrator(AppSettings settings) => _s = settings;

    public static double ApplyCurve(IReadOnlyList<double[]> points, double reported)
    {
        var pts = points.Where(p => p.Length >= 2).OrderBy(p => p[0]).ToList();
        if (pts.Count == 0) return reported;
        if (reported <= pts[0][0]) return Clamp(pts[0][1]);
        for (var i = 1; i < pts.Count; i++)
        {
            if (reported <= pts[i][0])
            {
                var (x0, y0, x1, y1) = (pts[i - 1][0], pts[i - 1][1], pts[i][0], pts[i][1]);
                return x1 == x0 ? Clamp(y1) : Clamp(y0 + (y1 - y0) * (reported - x0) / (x1 - x0));
            }
        }
        return Clamp(pts[^1][1]);
    }

    /// <summary>Curve derived from capacities when none is configured: reserve scales with the capacity ratio.</summary>
    public static List<double[]> DerivedCurve(double stockMah, double modMah)
    {
        var ratio = stockMah <= 0 || modMah <= 0 ? 1 : Math.Min(1, modMah / stockMah);
        var cutoff = Math.Round((1 - ratio) * 20, 1); // up to 20% reserve for much smaller cells
        return new() { new[] { 0.0, 0.0 }, new[] { cutoff, 0.0 }, new[] { 100.0, 100.0 } };
    }

    public CalibratedBattery Update(BatteryReading reading)
    {
        if (_s.IsStockProfile)
        {
            _smoothed = _last = null;
            var raw = Clamp(reading.RawPercent);
            TimeSpan? left = _s.StockRuntimeHours > 0 && !reading.Charging ? TimeSpan.FromHours(_s.StockRuntimeHours * raw / 100.0) : null;
            return new CalibratedBattery(reading.RawPercent, Math.Round(raw), reading.Charging, left);
        }
        var scaled = _s.FullAtReportedPercent is > 0 and < 100
            ? Clamp(reading.RawPercent * 100 / _s.FullAtReportedPercent)
            : reading.RawPercent;
        if (_s.ScaleToCapacity && _s.StockCapacityMah > 0 && _s.ModCapacityMah > 0)
            scaled = Clamp(100 - (100 - scaled) * _s.StockCapacityMah / _s.ModCapacityMah);
        var curve = _s.Curve is { Count: > 0 } ? _s.Curve
            : _s.ScaleToCapacity ? new List<double[]>() : DerivedCurve(_s.StockCapacityMah, _s.ModCapacityMah);
        var mapped = ApplyCurve(curve, scaled);

        var alpha = Math.Clamp(_s.SmoothingAlpha, 0.01, 1);
        // A big jump up while not charging means an unobserved recharge: restart smoothing from the new level
        // (judged on the unsmoothed reading so smoothing can't hide it).
        var recharged = !reading.Charging && _last is { } prev && mapped - prev >= 10;
        _smoothed = _smoothed is null || recharged ? mapped : _smoothed + alpha * (mapped - _smoothed);
        var shown = _smoothed.Value;

        // Never climb while discharging (jitter).
        if (!reading.Charging && !recharged && _last is { } last && shown > last) shown = last;
        _last = shown;

        TimeSpan? remaining = null;
        if (_s.StockRuntimeHours > 0 && _s.StockCapacityMah > 0 && !reading.Charging)
        {
            var hours = _s.StockRuntimeHours * (_s.ModCapacityMah / _s.StockCapacityMah) * shown / 100.0;
            remaining = TimeSpan.FromHours(hours);
        }
        return new CalibratedBattery(reading.RawPercent, Math.Round(shown), reading.Charging, remaining);
    }

    private static double Clamp(double v) => Math.Clamp(v, 0, 100);
}

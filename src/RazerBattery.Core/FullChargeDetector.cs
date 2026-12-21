namespace RazerBattery.Core;

/// <summary>
/// Signals once per charge: at 100% while charging, or when charging stops near full. Fed with freshly calibrated
/// (unsmoothed) percentages so the display's never-climb clamp cannot hide completion.
/// </summary>
public sealed class FullChargeDetector
{
    private bool _wasCharging;
    private bool _notified;

    /// <summary>Returns true exactly once when the battery has finished charging.</summary>
    public bool Update(double percent, bool charging)
    {
        if (percent < 95 || (charging && !_wasCharging && percent < 99.5)) _notified = false;
        var full = (charging && percent >= 99.5) || (_wasCharging && !charging && percent >= 97);
        _wasCharging = charging;
        if (!full || _notified) return false;
        _notified = true;
        return true;
    }
}
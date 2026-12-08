using System.Globalization;

namespace RazerBattery.Core;

public static class PollSchedule
{
    /// <summary>When the next battery read is due. An explicit retry deadline (mouse asleep) wins over the regular interval.</summary>
    public static DateTime NextDue(DateTime lastPoll, TimeSpan interval, DateTime? retryAt) => retryAt ?? lastPoll + interval;
}

public static class BatteryLog
{
    /// <summary>One CSV row (time,raw,shown,charging), culture-independent so decimal commas never add columns.</summary>
    public static string Line(DateTime time, double rawPercent, double shownPercent, bool charging) =>
        string.Create(CultureInfo.InvariantCulture, $"{time:o},{rawPercent:0.0},{shownPercent:0},{charging}\n");
}

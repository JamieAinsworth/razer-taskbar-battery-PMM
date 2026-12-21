using RazerBattery.Core;
using Xunit;

namespace RazerBattery.Tests;

public class ProtocolTests
{
    [Fact]
    public void BuildReport_LaysOutHeaderAndCrc()
    {
        var r = RazerV4Protocol.BuildReport(0x07, 0x80, 2, new byte[] { 0, 0 });
        Assert.Equal(90, r.Length);
        Assert.Equal(0x1F, r[1]);
        Assert.Equal(2, r[5]);
        Assert.Equal(0x07, r[6]);
        Assert.Equal(0x80, r[7]);
        Assert.Equal(2 ^ 0x07 ^ 0x80, r[88]); // CRC covers bytes 2..87 only
    }

    private static byte[] Response(byte status, byte cls, byte id, params byte[] data)
    {
        var r = new byte[90];
        r[0] = status; r[5] = (byte)data.Length; r[6] = cls; r[7] = id;
        data.CopyTo(r, 8);
        r[88] = RazerV4Protocol.Crc(r);
        return r;
    }

    private sealed class FakeTransport : IRazerTransport
    {
        public Queue<byte[]> Replies = new();
        public int Sent;
        public void Send(byte[] report) => Sent++;
        public byte[] Receive() => Replies.Dequeue();
        public void Dispose() { }
    }

    [Fact]
    public void ReadBattery_RetriesWhileBusyAndScalesByte()
    {
        var t = new FakeTransport();
        t.Replies.Enqueue(Response(0x01, 0x07, 0x80));
        t.Replies.Enqueue(Response(0x02, 0x07, 0x80, 0, 128));
        t.Replies.Enqueue(Response(0x02, 0x07, 0x84, 0, 1));
        var reading = new RazerV4Client(t, busyDelay: TimeSpan.Zero).ReadBattery();
        Assert.Equal(128 * 100 / 255.0, reading.RawPercent, 3);
        Assert.True(reading.Charging);
    }

    [Fact]
    public void NoResponseStatus_ThrowsMouseUnreachable()
    {
        var t = new FakeTransport();
        t.Replies.Enqueue(Response(0x04, 0x07, 0x80, 0, 0));
        Assert.Throws<MouseUnreachableException>(() => new RazerV4Client(t, busyDelay: TimeSpan.Zero).ReadBattery());
    }

    [Fact]
    public void BadCrc_Throws()
    {
        var r = Response(0x02, 0x07, 0x80, 0, 1);
        r[88] ^= 0xFF;
        Assert.Throws<InvalidDataException>(() => RazerV4Protocol.ParseResponse(r, 0x07, 0x80, out _));
    }
}

public class CalibrationTests
{
    private static AppSettings NoSmoothing() => new() { SmoothingAlpha = 1, ScaleToCapacity = false, Curve = new() { new[] { 0.0, 0.0 }, new[] { 8.0, 0.0 }, new[] { 100.0, 100.0 } } };

    [Theory]
    [InlineData(0, 0)]
    [InlineData(8, 0)]
    [InlineData(54, 50)]
    [InlineData(100, 100)]
    public void CurveOnly_MapsReportedPercent(double reported, double expected)
    {
        var c = new BatteryCalibrator(NoSmoothing());
        Assert.Equal(expected, c.Update(new BatteryReading(reported, false)).Percent);
    }

    [Fact]
    public void CustomCurve_Interpolates()
    {
        var s = NoSmoothing();
        s.Curve = new() { new[] { 0.0, 0.0 }, new[] { 50.0, 25.0 }, new[] { 100.0, 100.0 } };
        var c = new BatteryCalibrator(s);
        Assert.Equal(62, c.Update(new BatteryReading(75, false)).Percent); // 25 + 0.5 * 75
    }

    [Fact]
    public void EmptyCurve_FallsBackToCapacityDerivedReserve()
    {
        var s = NoSmoothing();
        s.Curve = null; s.StockCapacityMah = 300; s.ModCapacityMah = 150;
        var c = new BatteryCalibrator(s);
        Assert.Equal(0, c.Update(new BatteryReading(10, false)).Percent); // reserve = 10%
        Assert.Equal(100, new BatteryCalibrator(s).Update(new BatteryReading(100, false)).Percent);
    }

    [Fact]
    public void Discharging_DoesNotClimbSlightly_ButAcceptsRecharge()
    {
        var c = new BatteryCalibrator(NoSmoothing());
        Assert.Equal(50, c.Update(new BatteryReading(54, false)).Percent);
        Assert.Equal(50, c.Update(new BatteryReading(58, false)).Percent);
        Assert.Equal(89, c.Update(new BatteryReading(90, false)).Percent);
    }

    [Fact]
    public void Smoothing_MovesPartwayToNewValue()
    {
        var c = new BatteryCalibrator(new AppSettings { SmoothingAlpha = 0.5, ScaleToCapacity = false, Curve = new() { new[] { 0.0, 0.0 }, new[] { 100.0, 100.0 } } });
        c.Update(new BatteryReading(100, false));
        Assert.Equal(80, c.Update(new BatteryReading(60, false)).Percent);
    }

    [Fact]
    public void RuntimeEstimate_ScalesWithCapacityRatio()
    {
        var s = NoSmoothing();
        s.StockRuntimeHours = 100; s.StockCapacityMah = 500; s.ModCapacityMah = 150;
        var r = new BatteryCalibrator(s).Update(new BatteryReading(100, false)).Remaining;
        Assert.Equal(30, r!.Value.TotalHours, 3);
    }

    [Theory]
    [InlineData(100, 100)]
    [InlineData(90, 79)]   // 10 points lost on 320 mAh = 21.3% of 150 mAh
    [InlineData(53.1, 0)]  // floor
    [InlineData(10, 0)]
    public void CapacityScaling_ScalesDrainByStockOverMod(double reported, double expected)
    {
        var c = new BatteryCalibrator(new AppSettings { SmoothingAlpha = 1, ScaleToCapacity = true, Curve = null });
        Assert.Equal(expected, c.Update(new BatteryReading(reported, false)).Percent);
    }

    [Fact]
    public void FullAtReportedPercent_MapsCellFullTo100()
    {
        var s = new AppSettings { SmoothingAlpha = 1, FullAtReportedPercent = 80, Curve = new() { new[] { 0.0, 0.0 }, new[] { 100.0, 100.0 } } };
        var c = new BatteryCalibrator(s);
        Assert.Equal(100, c.Update(new BatteryReading(80, false)).Percent);
        Assert.Equal(50, new BatteryCalibrator(s).Update(new BatteryReading(40, false)).Percent);
    }
}

public class SessionTests
{
    private sealed class Dummy : IRazerTransport
    {
        public void Send(byte[] report) { }
        public byte[] Receive() => new byte[RazerV4Protocol.ReportLength];
        public void Dispose() { }
    }

    private static RazerSession Make(Func<(IRazerTransport?, string?)> open, List<string>? log = null) =>
        new(open, attempts: 3, backoff: _ => TimeSpan.Zero, sleep: _ => { }, log: log is null ? null : log.Add);

    [Fact]
    public void Execute_RetriesTransientFailureOnFreshHandle()
    {
        var opens = 0; var calls = 0; var log = new List<string>();
        var s = Make(() => { opens++; return (new Dummy(), null); }, log);
        var result = s.Execute(_ => ++calls < 3 ? throw new HidTransportException("GetFeature failed.", unchecked((int)0x8007001F)) : 42);
        Assert.Equal(42, result);
        Assert.Equal(3, opens);
        Assert.Equal(2, log.Count);
        Assert.Contains("0x8007001F", log[0]);
    }

    [Fact]
    public void Execute_GivesUpAfterAttemptsWithLastError()
    {
        var opens = 0;
        var s = Make(() => { opens++; return (null, "dongle not found"); });
        var ex = Assert.Throws<DeviceNotFoundException>(() => s.Execute(_ => 1));
        Assert.Equal("dongle not found", ex.Message);
        Assert.Equal(3, opens);
    }

    [Fact]
    public void Execute_DoesNotRetryAsleepMouse()
    {
        var calls = 0;
        var s = Make(() => (new Dummy(), null));
        Assert.Throws<MouseUnreachableException>(() => s.Execute<int>(_ => { calls++; throw new MouseUnreachableException(); }));
        Assert.Equal(1, calls);
    }
}

public class SchedulingTests
{
    [Fact]
    public void Recharge_FromUnsmoothedReading_ResetsSmoothing()
    {
        var c = new BatteryCalibrator(new AppSettings { Curve = new() { new[] { 0.0, 0.0 }, new[] { 100.0, 100.0 } }, SmoothingAlpha = 0.5 });
        Assert.Equal(80, c.Update(new BatteryReading(80, false)).Percent);
        Assert.Equal(100, c.Update(new BatteryReading(100, false)).Percent);
        Assert.Equal(100, c.Update(new BatteryReading(100, false)).Percent);
    }

    [Theory]
    [InlineData("{\"MouseRateRules\": null}")]
    [InlineData("{\"MouseRateRules\": [null]}")]
    [InlineData("{\"Curve\": [null]}")]
    public void Load_RejectsNullCollections(string json)
    {
        var path = Path.GetTempFileName();
        try
        {
            File.WriteAllText(path, json);
            Assert.Throws<InvalidDataException>(() => AppSettings.Load(path));
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void NextDue_RetryDeadlineOverridesLongGameInterval()
    {
        var last = new DateTime(2026, 1, 1, 12, 0, 0);
        Assert.Equal(last.AddSeconds(300), PollSchedule.NextDue(last, TimeSpan.FromSeconds(300), null));
        Assert.Equal(last.AddSeconds(15), PollSchedule.NextDue(last, TimeSpan.FromSeconds(300), last.AddSeconds(15)));
    }

    [Fact]
    public void LogLine_UsesInvariantCulture()
    {
        var old = System.Globalization.CultureInfo.CurrentCulture;
        System.Globalization.CultureInfo.CurrentCulture = new System.Globalization.CultureInfo("de-DE");
        try
        {
            var cols = BatteryLog.Line(new DateTime(2026, 1, 1), 67.1, 100, false).TrimEnd().Split(',');
            Assert.Equal(4, cols.Length);
            Assert.Equal("67.1", cols[1]);
        }
        finally { System.Globalization.CultureInfo.CurrentCulture = old; }
    }
}

public class MouseRateTests
{
    [Fact]
    public void ResolveRule_IgnoresDefault()
    {
        var s = Settings();
        Assert.Equal(8000, MouseRates.ResolveRule(s, "cs2"));
        Assert.Null(MouseRates.ResolveRule(s, "notepad"));
        Assert.Null(MouseRates.ResolveRule(s, null));
    }

    [Fact]
    public void AddOrUpdateRule_NormalizesAndReplaces()
    {
        var s = new AppSettings();
        MouseRates.AddOrUpdateRule(s, "CS2.exe", 8000);
        MouseRates.AddOrUpdateRule(s, "cs2", 4000);
        Assert.Single(s.MouseRateRules);
        Assert.Equal("CS2", s.MouseRateRules[0].Process);
        Assert.Equal(4000, MouseRates.Resolve(s, "cs2"));
        Assert.Throws<ArgumentOutOfRangeException>(() => MouseRates.AddOrUpdateRule(s, "x", 1234));
        Assert.True(MouseRates.RemoveRule(s, "cs2.exe"));
        Assert.Empty(s.MouseRateRules);
    }

    [Fact]
    public void Detail_IncludesRawChargingAndRuntime()
    {
        var d = new CalibratedBattery(67, 100, true, TimeSpan.FromMinutes(95)).Detail();
        Assert.Equal("mouse reports 67%, charging, ~1h 35m left", d);
        Assert.Equal("mouse reports 40%", new CalibratedBattery(40, 50, false, null).Detail());
    }

    private static AppSettings Settings() => new()
    {
        MousePollingHz = 1000,
        MouseRateRules = new()
        {
            new MouseRateRule { Process = "cs2.exe", Hz = 8000 },
            new MouseRateRule { Process = "VALORANT*", Hz = 4000 },
            new MouseRateRule { Process = "bad", Hz = 1234 },
        },
    };

    [Theory]
    [InlineData("cs2", true)]
    [InlineData("CS2.EXE", true)]
    [InlineData("cs20", false)]
    public void ExactMatch_IgnoresCaseAndExe(string name, bool expected) =>
        Assert.Equal(expected, MouseRates.Matches("cs2.exe", name));

    [Theory]
    [InlineData("VALORANT-Win64-Shipping", true)]
    [InlineData("MyVALORANT", false)]
    public void Wildcard_MatchesPrefix(string name, bool expected) =>
        Assert.Equal(expected, MouseRates.Matches("VALORANT*", name));

    [Fact]
    public void Resolve_RuleOverridesDefault_ElseDefault()
    {
        var s = Settings();
        Assert.Equal(8000, MouseRates.Resolve(s, "cs2"));
        Assert.Equal(4000, MouseRates.Resolve(s, "VALORANT-Win64-Shipping"));
        Assert.Equal(1000, MouseRates.Resolve(s, "notepad"));
        Assert.Equal(1000, MouseRates.Resolve(s, null));
        Assert.Equal(1000, MouseRates.Resolve(s, "bad")); // unsupported rate is ignored
    }

    [Fact]
    public void Resolve_NoDefault_MeansLeaveAlone()
    {
        var s = Settings();
        s.MousePollingHz = null;
        Assert.Null(MouseRates.Resolve(s, "notepad"));
        Assert.Equal(8000, MouseRates.Resolve(s, "cs2"));
    }

    [Fact]
    public void Settings_SurviveSaveAndLoad()
    {
        var path = Path.GetTempFileName();
        Settings().Save(path);
        var loaded = AppSettings.Load(path);
        File.Delete(path);
        Assert.Equal(1000, loaded.MousePollingHz);
        Assert.Equal(8000, MouseRates.Resolve(loaded, "cs2"));
    }
}

public class PollingRateProtocolTests
{
    private static byte[] Response(byte status, byte cls, byte id, params byte[] data)
    {
        var r = new byte[90];
        r[0] = status; r[5] = (byte)data.Length; r[6] = cls; r[7] = id;
        data.CopyTo(r, 8);
        r[88] = RazerV4Protocol.Crc(r);
        return r;
    }

    private sealed class FakeTransport : IRazerTransport
    {
        public Queue<byte[]> Replies = new();
        public List<byte[]> Sent = new();
        public void Send(byte[] report) => Sent.Add(report);
        public byte[] Receive() => Replies.Dequeue();
        public void Dispose() { }
    }

    [Theory]
    [InlineData(0x08, 1000)]
    [InlineData(0x04, 2000)]
    [InlineData(0x02, 4000)]
    [InlineData(0x01, 8000)]
    public void ReadPollingRate_DecodesCode(byte code, int hz)
    {
        var t = new FakeTransport();
        t.Replies.Enqueue(Response(0x02, 0x00, 0xC0, 1, code));
        Assert.Equal(hz, new RazerV4Client(t, busyDelay: TimeSpan.Zero).ReadPollingRate());
    }

    [Fact]
    public void SetPollingRate_SendsCodeAndVerifies()
    {
        var t = new FakeTransport();
        t.Replies.Enqueue(Response(0x02, 0x00, 0x40, 1, 0x01));
        t.Replies.Enqueue(Response(0x02, 0x00, 0xC0, 1, 0x01));
        Assert.Equal(8000, new RazerV4Client(t, busyDelay: TimeSpan.Zero).SetPollingRate(8000, settleMs: 0));
        Assert.Equal(0x00, t.Sent[0][6]);
        Assert.Equal(0x40, t.Sent[0][7]);
        Assert.Equal(0x01, t.Sent[0][8]);
        Assert.Equal(0x01, t.Sent[0][9]);
    }

    [Fact]
    public void SetPollingRate_ThrowsIfMouseKeepsOldRate()
    {
        var t = new FakeTransport();
        t.Replies.Enqueue(Response(0x02, 0x00, 0x40, 1, 0x02));
        t.Replies.Enqueue(Response(0x02, 0x00, 0xC0, 1, 0x08));
        Assert.Throws<InvalidOperationException>(() => new RazerV4Client(t, busyDelay: TimeSpan.Zero).SetPollingRate(4000, settleMs: 0));
    }
}
public class ProfileTests
{
    [Theory]
    [InlineData("Stock", 320, 150)]
    [InlineData("Mod", 320, 320)]
    public void StockProfileShowsRawPercent(string profile, double stock, double mod)
    {
        var s = new AppSettings { BatteryProfile = profile, StockCapacityMah = stock, ModCapacityMah = mod, FullAtReportedPercent = 67, ScaleToCapacity = true };
        var c = new BatteryCalibrator(s);
        foreach (var raw in new[] { 65.0, 66.0, 64.0, 90.0 })
            Assert.Equal(raw, c.Update(new BatteryReading(raw, false)).Percent);
    }

    [Fact]
    public void ModProfileStillCalibrates() =>
        Assert.NotEqual(65, new BatteryCalibrator(new AppSettings()).Update(new BatteryReading(65, false)).Percent);
}

public class FullChargeDetectorTests
{
    [Fact]
    public void Fires_when_charging_reaches_full_only_once()
    {
        var d = new FullChargeDetector();
        Assert.False(d.Update(80, true));
        Assert.True(d.Update(100, true));
        Assert.False(d.Update(100, true));
    }

    [Fact]
    public void Fires_when_charging_stops_near_full_after_a_lower_charging_sample()
    {
        var d = new FullChargeDetector();
        Assert.False(d.Update(96, true));
        Assert.True(d.Update(100, false));
    }

    [Fact]
    public void Rearms_after_discharging_below_threshold()
    {
        var d = new FullChargeDetector();
        d.Update(99, true); d.Update(100, true);
        Assert.False(d.Update(90, false));
        Assert.False(d.Update(94, true));
        Assert.True(d.Update(100, true));
    }

    [Fact]
    public void Calibrated_unsmoothed_reading_reaches_full_where_smoothed_display_would_not()
    {
        var s = new AppSettings { BatteryProfile = "Mod", FullAtReportedPercent = 100 };
        var display = new BatteryCalibrator(s);
        display.Update(new BatteryReading(96, true));
        Assert.True(display.Update(new BatteryReading(100, false)).Percent < 99);
        var d = new FullChargeDetector();
        d.Update(new BatteryCalibrator(s).Update(new BatteryReading(96, true)).Percent, true);
        Assert.True(d.Update(new BatteryCalibrator(s).Update(new BatteryReading(100, false)).Percent, false));
    }
}

public class GlassContrastTests
{
    private static readonly (int, int, int)[] DarkText = { (255, 255, 255), (205, 205, 205), (255, 153, 164) };
    private static readonly (int, int, int)[] LightText = { (26, 26, 26), (70, 70, 70), (196, 43, 28) };

    [Theory]
    [InlineData(0)] [InlineData(128)] [InlineData(255)]
    public void Dark_tint_keeps_text_readable_over_any_backdrop(double backdrop)
    {
        var bg = GlassContrast.Blend(backdrop, 20, GlassContrast.RequiredAlpha(backdrop, 20, 60, 0x25));
        foreach (var fg in DarkText) Assert.True(GlassContrast.Ratio(fg, (int)Math.Round(bg)) >= 4.5, $"{fg} over {bg}");
    }

    [Theory]
    [InlineData(0)] [InlineData(128)] [InlineData(255)]
    public void Light_tint_keeps_text_readable_over_any_backdrop(double backdrop)
    {
        var bg = GlassContrast.Blend(backdrop, 243, GlassContrast.RequiredAlpha(backdrop, 243, 236, 150));
        foreach (var fg in LightText) Assert.True(GlassContrast.Ratio(fg, (int)Math.Round(bg)) >= 4.5, $"{fg} over {bg}");
    }
}

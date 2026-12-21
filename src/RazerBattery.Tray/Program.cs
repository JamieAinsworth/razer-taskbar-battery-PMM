using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using RazerBattery.Core;

namespace RazerBattery.Tray;

internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (args.Length > 0 && args[0] == "--snapshot")
        {
            ApplicationConfiguration.Initialize();
            var f = new FlyoutForm(_ => { }, () => { });
            f.UpdateState(new CalibratedBattery(67, 100, false, TimeSpan.FromMinutes(95)), 4000, null);
            f.Show(); Application.DoEvents();
            using (var bmp = new Bitmap(f.Width, f.Height)) { f.DrawToBitmap(bmp, new Rectangle(0, 0, f.Width, f.Height)); bmp.Save(args[1] + "\\fly.png"); }
            // Live capture of the real screen (includes the acrylic backdrop, which DrawToBitmap can't see).
            f.ShowNearTray(); Application.DoEvents(); Thread.Sleep(800); Application.DoEvents();
            using (var live = new Bitmap(f.Width, f.Height)) { using var lg = Graphics.FromImage(live); lg.CopyFromScreen(f.Location, Point.Empty, f.Size); live.Save(args[1] + "\\fly-live.png"); }
            var s = new AppSettings(); s.MouseRateRules.Add(new MouseRateRule { Process = "cs2", Hz = 8000 });
            var r = new RulesForm(s, () => { });
            r.TopMost = true; r.Show(); Application.DoEvents(); Thread.Sleep(1000); Application.DoEvents();
            using (var bmp = new Bitmap(r.Width, r.Height)) { using var rg = Graphics.FromImage(bmp); rg.CopyFromScreen(r.Location, Point.Empty, r.Size); bmp.Save(args[1] + "\\rules.png"); }
            return;
        }
        using var mutex = new Mutex(true, "RazerBatteryTray.SingleInstance", out var isNew);
        if (!isNew) return;
        ApplicationConfiguration.Initialize();
        // UI-thread exceptions are logged and survived. Worker-thread entry points catch their own exceptions;
        // the AppDomain hook below is only a last-chance diagnostic and cannot keep the process alive.
        Application.SetUnhandledExceptionMode(UnhandledExceptionMode.CatchException);
        Application.ThreadException += (_, e) => TrayApp.WriteDiag("UI exception: " + e.Exception);
        AppDomain.CurrentDomain.UnhandledException += (_, e) => TrayApp.WriteDiag("FATAL: " + e.ExceptionObject);
        TaskScheduler.UnobservedTaskException += (_, e) => { TrayApp.WriteDiag("Task exception: " + e.Exception); e.SetObserved(); };
        TrayApp.WriteDiag($"start pid {Environment.ProcessId}");
        AppDomain.CurrentDomain.ProcessExit += (_, _) => TrayApp.WriteDiag("exit (process ending normally)");
        Microsoft.Win32.SystemEvents.SessionEnding += (_, e) => TrayApp.WriteDiag($"session ending: {e.Reason}");
        using var app = new TrayApp();
        Application.Run();
    }
}

internal static class StringExtensions
{
    public static string Truncate(this string s, int max) => s.Length > max ? s[..max] : s;
}

internal sealed class TrayApp : IDisposable
{
    private static readonly string SettingsPath = Path.Combine(AppContext.BaseDirectory, "settings.json");
    private static readonly string LogPath = Path.Combine(AppContext.BaseDirectory, "battery-log.csv");
    private const string RunKey = @"Software\Microsoft\Windows\CurrentVersion\Run";

    private static readonly string DiagPath = Path.Combine(AppContext.BaseDirectory, "hid-errors.log");
    private readonly RazerSession _session;

    // Underlying HID errors (with HRESULT) for diagnosing intermittent link problems; trimmed when large.
    private static readonly object DiagLock = new();

    internal static void WriteDiag(string message)
    {
        try
        {
            lock (DiagLock) { WriteDiagLocked(message); }
        }
        catch { /* diagnostics must never break the app */ }
    }

    private static void WriteDiagLocked(string message)
    {
        {
            var info = new FileInfo(DiagPath);
            if (info.Exists && info.Length > 256 * 1024) File.Delete(DiagPath);
            File.AppendAllText(DiagPath, $"{DateTime.Now:o} {message}{Environment.NewLine}");
        }
    }

    private readonly NotifyIcon _icon = new() { Visible = true };
    private readonly System.Windows.Forms.Timer _timer = new();
    private readonly ToolStripMenuItem _startup = new("Start with Windows");
    private AppSettings _settings;
    private BatteryCalibrator _calibrator;
    private Icon? _currentIcon;

    private DateTime _lastPoll = DateTime.MinValue;
    private string? _lastText;
    private BatteryReading? _lastReading; // last raw device reading, re-mapped when the profile changes
    private string? _staleWhy; // set while the last device read failed
    private bool _pollPending; // a poll was requested while device work was busy

    [DllImport("user32.dll")] private static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr hWnd, out uint pid);

    private static string? ForegroundProcessName()
    {
        try
        {
            GetWindowThreadProcessId(GetForegroundWindow(), out var pid);
            if (pid == 0) return null;
            using var p = Process.GetProcessById((int)pid);
            return p.ProcessName;
        }
        catch { return null; }
    }

    // Re-evaluated every tick, so focus changes and settings reloads take effect without a restart.
    private void Tick()
    {
        if (_exiting) return;
        try
        {
            var stamp = File.GetLastWriteTimeUtc(SettingsPath);
            if (stamp != _settingsStamp)
            {
                Reload();
                _settingsStamp = stamp; // only after a successful load, so a locked/invalid file is retried next tick
                return;
            }
        }
        catch { /* file mid-write or invalid JSON; keep current settings and retry next tick */ }
        var focused = ForegroundProcessName();
        SyncMouseRate(focused);
        if (!_hidBusy && DateTime.Now >= PollSchedule.NextDue(_lastPoll, PollInterval(focused), _retryAt)) Poll(); // scheduled polls never queue behind in-flight work
    }

    private DateTime? _retryAt; // asleep-retry deadline, independent of the regular/game interval
    private bool _exiting;
    private Task _hidTask = Task.CompletedTask;
    private bool _hidBusy; // serializes all HID work (battery reads and rate changes); UI thread only

    // 60 s (PollSeconds) normally; GamePollSeconds while a game that has a rule is focused.
    private TimeSpan PollInterval(string? focused)
    {
        var inGame = MouseRates.ResolveRule(_settings, focused) is not null;
        var seconds = inGame && _settings.GamePollSeconds > 0 ? _settings.GamePollSeconds : _settings.PollSeconds;
        return TimeSpan.FromSeconds(Math.Max(5, seconds));
    }

    private DateTime _settingsStamp = File.GetLastWriteTimeUtc(SettingsPath);

    public TrayApp()
    {
        _settings = AppSettings.Load(SettingsPath);
        _calibrator = new BatteryCalibrator(_settings);
        _session = new RazerSession(HidSharpTransport.Open, log: WriteDiag);

        var menu = new ContextMenuStrip();
        menu.Items.Add("Refresh now", null, (_, _) => Poll());
        BuildProfileMenu(menu);
        BuildRateMenu(menu);
        menu.Items.Add("Game rules...", null, (_, _) => ManageRules());
        menu.Items.Add("Edit settings.json", null, (_, _) => Process.Start(new ProcessStartInfo(SettingsPath) { UseShellExecute = true }));
        menu.Items.Add("Reload settings", null, (_, _) => ReloadFromMenu());
        _startup.Checked = IsStartupEnabled();
        _startup.Click += (_, _) => ToggleStartup();
        menu.Items.Add(_startup);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => Application.Exit());
        _icon.ContextMenuStrip = menu;
        _icon.MouseUp += (_, e) => { if (e.Button == MouseButtons.Left) ToggleFlyout(); };

        _timer.Interval = 2000;
        _timer.Tick += (_, _) => Tick();
        _timer.Start();

        // Show something right away; the first HID read can take seconds, so run it once the message loop is up.
        Show("…", Color.Gray, "Razer Viper V4 Pro: reading battery...");
        var first = new System.Windows.Forms.Timer { Interval = 50 };
        first.Tick += (_, _) => { first.Stop(); first.Dispose(); Poll(); };
        first.Start();
    }

    private readonly ToolStripMenuItem _rateMenu = new("Mouse polling rate");
    private readonly ToolStripMenuItem _rateStatus = new("") { Enabled = false };
    private int? _currentHz;
    private int? _baselineHz; // rate before a game rule took over
    private string? _rateError;
    private DateTime _nextRateAttempt = DateTime.MinValue;

    private readonly ToolStripMenuItem _stockItem = new("Stock battery (no calibration)");
    private readonly ToolStripMenuItem _modItem = new("150 mAh mod (calibrated)");

    private void BuildProfileMenu(ContextMenuStrip menu)
    {
        var parent = new ToolStripMenuItem("Battery profile");
        _stockItem.Click += (_, _) => SetProfile("Stock");
        _modItem.Click += (_, _) => SetProfile("Mod");
        parent.DropDownItems.AddRange(new ToolStripItem[] { _stockItem, _modItem });
        parent.DropDownOpening += (_, _) => RefreshProfileMenu();
        menu.Items.Add(parent);
        RefreshProfileMenu();
    }

    private void RefreshProfileMenu()
    {
        _stockItem.Checked = _settings.IsStockProfile;
        _modItem.Checked = !_settings.IsStockProfile;
    }

    private void SetProfile(string profile)
    {
        _settings.BatteryProfile = profile;
        if (profile == "Mod" && _settings.ModCapacityMah == _settings.StockCapacityMah)
            _icon.ShowBalloonTip(3000, "Razer battery", "modCapacityMah equals stockCapacityMah, so no calibration is applied. Edit settings.json.", ToolTipIcon.Info);
        try { _settings.Save(SettingsPath); _settingsStamp = File.GetLastWriteTimeUtc(SettingsPath); }
        catch (Exception ex) { _icon.ShowBalloonTip(3000, "Razer battery", $"Could not save settings: {ex.Message}", ToolTipIcon.Warning); }
        _calibrator = new BatteryCalibrator(_settings);
        RefreshProfileMenu();
        // Re-map the cached raw reading right away (keeping any stale marker), then refresh from the device.
        if (_lastReading is { } cached)
        {
            var res = _calibrator.Update(cached);
            var text = $"Razer Viper V4 Pro: {res.Percent:0}% ({res.Detail()})";
            Show(res.Percent.ToString("0"), ColorFor(res), _staleWhy is null ? text : $"{text} - stale ({_staleWhy})", res.Charging);
            _lastText = text;
            _lastResult = res;
            _flyout?.UpdateState(_lastResult, _currentHz, _rateError);
        }
        Poll();
    }

    private void BuildRateMenu(ContextMenuStrip menu)
    {
        foreach (var hz in MouseRates.MenuRates)
        {
            var rate = hz;
            var item = new ToolStripMenuItem($"{rate} Hz") { Tag = rate };
            item.Click += (_, _) => SetDefaultRate(rate);
            _rateMenu.DropDownItems.Add(item);
        }
        _rateMenu.DropDownItems.Add(new ToolStripSeparator());
        _rateMenu.DropDownItems.Add(_rateStatus);
        _rateMenu.DropDownOpening += (_, _) => RefreshRateMenu();
        menu.Items.Add(_rateMenu);
        RefreshRateMenu();
    }

    private void RefreshRateMenu()
    {
        foreach (var i in _rateMenu.DropDownItems.OfType<ToolStripMenuItem>())
            i.Checked = i.Tag is int hz && hz == _currentHz;
        _rateMenu.Text = _currentHz is { } c ? $"Mouse polling rate ({c} Hz)" : "Mouse polling rate";
        _rateStatus.Text = _rateError is { } e ? $"Error: {e}".Truncate(60) : "Game rules override the default";
        _flyout?.UpdateState(_lastResult, _currentHz, _rateError);
    }

    private CalibratedBattery? _lastResult;
    private FlyoutForm? _flyout;
    private DateTime _flyoutHiddenAt = DateTime.MinValue;

    private void ToggleFlyout()
    {
        // Clicking the icon deactivates (hides) the flyout first; don't immediately reopen it.
        if (DateTime.Now - _flyoutHiddenAt < TimeSpan.FromMilliseconds(300)) return;
        _flyout?.Dispose();
        _flyout = new FlyoutForm(SetDefaultRate, ManageRules, _settings.FlyoutBottomMargin);
        _flyout.FormClosed += (_, _) => { _flyoutHiddenAt = DateTime.Now; _flyout = null; };
        _flyout.UpdateState(_lastResult, _currentHz, _rateError);
        _flyout.ShowNearTray();
        SyncMouseRate(ForegroundProcessName());
    }

    private RulesForm? _rulesForm;

    private void ManageRules()
    {
        if (_rulesForm is not null) { _rulesForm.Activate(); return; }
        _rulesForm = new RulesForm(_settings, () =>
        {
            _settings.Save(SettingsPath);
            _settingsStamp = File.GetLastWriteTimeUtc(SettingsPath);
            _nextRateAttempt = DateTime.MinValue; // re-evaluate against the focused app right away
        });
        _rulesForm.FormClosed += (_, _) => _rulesForm = null;
        _rulesForm.Show();
        _rulesForm.Activate();
    }

    private void SetDefaultRate(int hz)
    {
        _settings.MousePollingHz = hz;
        _settings.Save(SettingsPath);
        _settingsStamp = File.GetLastWriteTimeUtc(SettingsPath);
        _nextRateAttempt = DateTime.MinValue;
        SyncMouseRate(ForegroundProcessName());
    }

    // Like VibranceGUI: a rule's rate applies only while its app is focused; on losing focus the rate from before
    // the game (or the explicit default) is restored. The mouse is only contacted when the wanted rate differs
    // from the last known one; failures back off for 15 s.
    private int? WantedRate(string? focusedProcess)
    {
        if (MouseRates.ResolveRule(_settings, focusedProcess) is { } rule) return rule;
        return MouseRates.Resolve(_settings, null) ?? _baselineHz;
    }

    private void RunHid(Action work, Action<Exception?> done)
    {
        _hidBusy = true;
        var ui = SynchronizationContext.Current!;
        _hidTask = Task.Run(() =>
        {
            // Nothing may escape this task body: an unhandled exception on a worker thread would end the process.
            Exception? error = null;
            try { work(); } catch (Exception ex) { error = ex; }
            try
            {
                ui.Post(_ =>
                {
                    _hidBusy = false;
                    try { done(error); }
                    catch (Exception ex) { WriteDiag("HID completion failed: " + ex); }
                    try { if (_pollPending && !_hidBusy) { _pollPending = false; Poll(); } }
                    catch (Exception ex) { WriteDiag("Queued poll failed: " + ex); }
                }, null);
            }
            catch (Exception ex)
            {
                WriteDiag("Could not post HID completion: " + ex);
            }
        });
    }

    private void SyncMouseRate(string? focusedProcess)
    {
        if (_exiting || _hidBusy || DateTime.Now < _nextRateAttempt) return;
        var rule = MouseRates.ResolveRule(_settings, focusedProcess);
        var fallback = MouseRates.Resolve(_settings, null);
        if (_currentHz is not null)
        {
            var wanted = rule ?? fallback ?? _baselineHz;
            if (wanted is null || wanted == _currentHz) { if (rule is null) _baselineHz = null; return; }
        }

        int? current = _currentHz, baseline = _baselineHz;
        RunHid(() =>
        {
            try
            {
                _session.Execute(client =>
                {
                    current ??= client.ReadPollingRate();
                    if (rule is not null) baseline ??= current;
                    if ((rule ?? fallback ?? baseline) is { } w && w != current)
                    {
                        // After a write the hardware rate is uncertain until the readback succeeds.
                        current = null;
                        current = client.SetPollingRate(w);
                    }
                    if (rule is null) baseline = null;
                    return 0;
                });
            }
            finally { _rateResult = new RateResult(current, baseline); } // readable at shutdown without the UI callback
        }, error =>
        {
            ApplyRateResult();
            _rateError = error?.Message;
            if (error is not null) _nextRateAttempt = DateTime.Now.AddSeconds(15);
            RefreshRateMenu();
        });
    }

    private sealed record RateResult(int? Current, int? Baseline);
    private volatile RateResult? _rateResult;

    private void ApplyRateResult()
    {
        if (_rateResult is not { } r) return;
        _currentHz = r.Current;
        _baselineHz = r.Baseline;
        _rateResult = null;
    }

    // Throws if the file can't be read/parsed, leaving the current settings untouched.
    private void Reload()
    {
        var settings = AppSettings.Load(SettingsPath);
        _settings = settings;
        _calibrator = new BatteryCalibrator(settings);
        _rulesForm?.Close();
        _nextRateAttempt = DateTime.MinValue;
        Poll();
    }

    private void ReloadFromMenu()
    {
        try { Reload(); _settingsStamp = File.GetLastWriteTimeUtc(SettingsPath); }
        catch (Exception ex) { _icon.ShowBalloonTip(3000, "Razer battery", $"Could not reload settings: {ex.Message}", ToolTipIcon.Warning); }
    }

    // The HID read can take seconds, so it runs off the UI thread and the result is applied back on it.
    private void Poll()
    {
        if (_exiting) return;
        if (_hidBusy) { _pollPending = true; return; }
        _pollPending = false;
        _lastPoll = DateTime.Now;
        _retryAt = null;
        BatteryReading? reading = null;
        RunHid(() => reading = _session.Execute(c => c.ReadBattery()), error => ApplyPoll(reading, error));
    }

    private void ApplyPoll(BatteryReading? reading, Exception? error)
    {
        if (_exiting) return;
        if (error is not null || reading is null)
        {
            // Never flash an error over a good value: keep it, mark it stale, and retry soon.
            _retryAt = DateTime.Now.AddSeconds(15);
            var asleep = error is MouseUnreachableException;
            var why = asleep ? "mouse asleep" : $"link error: {error?.Message}";
            if (!asleep) WriteDiag($"battery read failed: {(error is null ? "no reading" : RazerSession.Describe(error))}");
            if (_lastText is null) Show(asleep ? "--" : "!", Color.Gray, asleep ? "Mouse not responding (asleep or out of range)" : $"Battery read failed: {error?.Message}");
            else _icon.Text = $"{_lastText} - stale ({why})".Truncate(127);
            _staleWhy = why;
            return;
        }
        _retryAt = null;
        _staleWhy = null;
        var result = _calibrator.Update(reading);
        var text = $"Razer Viper V4 Pro: {result.Percent:0}% ({result.Detail()})";
        Show(result.Percent.ToString("0"), ColorFor(result), text, result.Charging);
        NotifyIfFull(reading);
        _lastReading = reading;
        _lastText = text;
        _lastResult = result;
        _flyout?.UpdateState(_lastResult, _currentHz, _rateError);
        if (_settings.LogCsv)
        {
            try { File.AppendAllText(LogPath, BatteryLog.Line(DateTime.Now, reading.RawPercent, result.Percent, reading.Charging)); }
            catch (Exception logEx) { _icon.Text = $"{text} (log failed: {logEx.Message})".Truncate(127); }
        }
    }

    private readonly FullChargeDetector _fullCharge = new();

    // Fires once per charge: at 100% while charging, or when charging stops near full.
    // Judged on a freshly calibrated (unsmoothed) reading so the display's never-climb clamp can't hide completion.
    private void NotifyIfFull(BatteryReading reading)
    {
        var r = new BatteryCalibrator(_settings).Update(reading);
        if (_fullCharge.Update(r.Percent, r.Charging) && _settings.NotifyWhenFull) _icon.ShowBalloonTip(5000, "Razer battery", "Mouse is fully charged.", ToolTipIcon.Info);
    }

    // If a game override is still active when we quit, put the mouse back to the default/baseline rate.
    private void RestoreRateOnExit()
    {
        if (_baselineHz is null) return;
        var target = MouseRates.Resolve(_settings, null) ?? _baselineHz;
        if (target is null || target == _currentHz) return;
        try
        {
            _session.Execute(c => c.SetPollingRate(target.Value));
        }
        catch { /* best effort on shutdown */ }
    }
    private static Color ColorFor(CalibratedBattery b) =>
        b.Charging ? Color.DodgerBlue : b.Percent <= 15 ? Color.IndianRed : b.Percent <= 35 ? Color.Orange : Color.LimeGreen;

    private void Show(string label, Color color, string tooltip, bool charging = false)
    {
        _icon.Text = tooltip.Length > 127 ? tooltip[..127] : tooltip; // NotifyIcon tooltip limit
        var old = _currentIcon;
        _currentIcon = Render(label, color, charging);
        _icon.Icon = _currentIcon;
        old?.Dispose();
    }

    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr handle);

    internal static Icon Render(string label, Color color, bool charging = false)
    {
        const int size = 32;
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            // Battery glyph: outline + terminal cap, filled in proportion to the level, number on top.
            var level = int.TryParse(label, out var pct) ? Math.Clamp(pct, 0, 100) / 100f : 0f;
            using var outline = new Pen(Color.White, 2f);
            using var fill = new SolidBrush(charging ? Color.FromArgb(46, 204, 64) : Color.FromArgb(235, 235, 235));
            g.FillRectangle(Brushes.White, 12, 1, 8, 4);
            var body = new Rectangle(7, 4, 18, 26);
            var inner = body.Height - 3;
            var h = (int)Math.Round(inner * level);
            g.FillRectangle(fill, body.X + 2, body.Y + 2 + inner - h, body.Width - 3, h);
            g.DrawRectangle(outline, body);
        }
        var handle = bmp.GetHicon();
        try { return (Icon)Icon.FromHandle(handle).Clone(); }
        finally { DestroyIcon(handle); }
    }

    private static bool IsStartupEnabled()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey);
        return key?.GetValue("RazerBatteryTray") is not null;
    }

    private void ToggleStartup()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKey, writable: true);
        if (key is null) return;
        if (IsStartupEnabled()) key.DeleteValue("RazerBatteryTray", false);
        else key.SetValue("RazerBatteryTray", $"\"{Environment.ProcessPath}\"");
        _startup.Checked = IsStartupEnabled();
    }

    public void Dispose()
    {
        _exiting = true;
        _timer.Stop();
        try { _hidTask.Wait(3000); } catch { /* ignore */ }
        ApplyRateResult(); // the worker's outcome, since its UI callback will never run
        RestoreRateOnExit();
        _timer.Dispose();
        _icon.Visible = false;
        _icon.Dispose();
        _currentIcon?.Dispose();
    }
}

using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Microsoft.Win32;
using RazerBattery.Core;

namespace RazerBattery.Tray;

internal static class Program
{
    [STAThread]
    private static void Main()
    {
        using var mutex = new Mutex(true, "RazerBatteryTray.SingleInstance", out var isNew);
        if (!isNew) return;
        ApplicationConfiguration.Initialize();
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

    private readonly NotifyIcon _icon = new() { Visible = true };
    private readonly System.Windows.Forms.Timer _timer = new();
    private readonly ToolStripMenuItem _startup = new("Start with Windows");
    private AppSettings _settings;
    private BatteryCalibrator _calibrator;
    private Icon? _currentIcon;

    private DateTime _lastPoll = DateTime.MinValue;
    private string? _lastText;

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
        try
        {
            var stamp = File.GetLastWriteTimeUtc(SettingsPath);
            if (stamp != _settingsStamp) { _settingsStamp = stamp; Reload(); return; }
        }
        catch { /* file mid-write or invalid JSON; keep current settings and retry next tick */ }
        var interval = PollIntervals.Resolve(_settings, ForegroundProcessName());
        if (DateTime.Now - _lastPoll >= interval) Poll();
    }

    private DateTime _settingsStamp = File.GetLastWriteTimeUtc(SettingsPath);

    public TrayApp()
    {
        _settings = AppSettings.Load(SettingsPath);
        _calibrator = new BatteryCalibrator(_settings);

        var menu = new ContextMenuStrip();
        menu.Items.Add("Refresh now", null, (_, _) => Poll());
        BuildIntervalMenu(menu);
        menu.Items.Add("Edit settings.json", null, (_, _) => Process.Start(new ProcessStartInfo(SettingsPath) { UseShellExecute = true }));
        menu.Items.Add("Reload settings", null, (_, _) => Reload());
        _startup.Checked = IsStartupEnabled();
        _startup.Click += (_, _) => ToggleStartup();
        menu.Items.Add(_startup);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => Application.Exit());
        _icon.ContextMenuStrip = menu;

        _timer.Interval = 2000;
        _timer.Tick += (_, _) => Tick();
        _timer.Start();
        Poll();
    }

    private static readonly int[] IntervalPresets = { 5, 10, 30, 60, 120, 300, 600 };
    private readonly ToolStripMenuItem _intervalMenu = new("Default poll interval");

    private void BuildIntervalMenu(ContextMenuStrip menu)
    {
        foreach (var s in IntervalPresets)
        {
            var seconds = s;
            var item = new ToolStripMenuItem(seconds < 60 ? $"{seconds} seconds" : $"{seconds / 60} min") { Tag = seconds };
            item.Click += (_, _) => SetDefaultInterval(seconds);
            _intervalMenu.DropDownItems.Add(item);
        }
        _intervalMenu.DropDownItems.Add(new ToolStripSeparator());
        _intervalMenu.DropDownItems.Add(new ToolStripMenuItem("Game rules still override this") { Enabled = false });
        _intervalMenu.DropDownOpening += (_, _) => RefreshIntervalChecks();
        menu.Items.Add(_intervalMenu);
        RefreshIntervalChecks();
    }

    private void RefreshIntervalChecks()
    {
        foreach (var i in _intervalMenu.DropDownItems.OfType<ToolStripMenuItem>())
            i.Checked = i.Tag is int s && s == _settings.PollSeconds;
        _intervalMenu.Text = $"Default poll interval ({_settings.PollSeconds}s)";
    }

    private void SetDefaultInterval(int seconds)
    {
        _settings.PollSeconds = seconds;
        _settings.Save(SettingsPath);
        _settingsStamp = File.GetLastWriteTimeUtc(SettingsPath);
        RefreshIntervalChecks();
        _lastPoll = DateTime.Now;
    }

    private void Reload()
    {
        _settings = AppSettings.Load(SettingsPath);
        _calibrator = new BatteryCalibrator(_settings);
        RefreshIntervalChecks();
        Poll();
    }

    private void Poll()
    {
        _lastPoll = DateTime.Now;
        try
        {
            using var transport = HidSharpTransport.TryOpen(out var failure);
            if (transport is null) { Show("--", Color.Gray, failure ?? "Mouse not found"); return; }

            var reading = new RazerV4Client(transport).ReadBattery();
            var result = _calibrator.Update(reading);
            var text = $"Razer Viper V4 Pro: {result.Percent:0}% (mouse reports {result.RawPercent:0}%)"
                + (result.Charging ? ", charging" : "")
                + (result.Remaining is { } r ? $", ~{(int)r.TotalHours}h {r.Minutes}m left" : "");
            Show(result.Percent.ToString("0"), ColorFor(result), text);
            _lastText = text;
            if (_settings.LogCsv)
                File.AppendAllText(LogPath, $"{DateTime.Now:o},{reading.RawPercent:0.0},{result.Percent:0},{reading.Charging}\n");
        }
        catch (MouseUnreachableException ex)
        {
            // Keep the last known value on the icon, and retry sooner than the normal interval.
            var interval = PollIntervals.Resolve(_settings, ForegroundProcessName());
            if (interval.TotalSeconds > 15) _lastPoll = DateTime.Now - interval + TimeSpan.FromSeconds(15);
            _icon.Text = (_lastText is null ? ex.Message : $"{_lastText} - mouse asleep").Truncate(127);
        }
        catch (Exception ex)
        {
            Show("!", Color.Gray, $"Battery read failed: {ex.Message}");
        }
    }

    private static Color ColorFor(CalibratedBattery b) =>
        b.Charging ? Color.DodgerBlue : b.Percent <= 15 ? Color.IndianRed : b.Percent <= 35 ? Color.Orange : Color.LimeGreen;

    private void Show(string label, Color color, string tooltip)
    {
        _icon.Text = tooltip.Length > 127 ? tooltip[..127] : tooltip; // NotifyIcon tooltip limit
        var old = _currentIcon;
        _currentIcon = Render(label, color);
        _icon.Icon = _currentIcon;
        old?.Dispose();
    }

    [DllImport("user32.dll")] private static extern bool DestroyIcon(IntPtr handle);

    private static Icon Render(string label, Color color)
    {
        const int size = 32;
        using var bmp = new Bitmap(size, size);
        using (var g = Graphics.FromImage(bmp))
        {
            g.SmoothingMode = SmoothingMode.AntiAlias;
            g.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            using var font = new Font("Segoe UI", label.Length >= 3 ? 14f : 19f, FontStyle.Bold, GraphicsUnit.Pixel);
            using var brush = new SolidBrush(color);
            var sz = g.MeasureString(label, font);
            g.DrawString(label, font, brush, (size - sz.Width) / 2, (size - sz.Height) / 2);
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
        _timer.Dispose();
        _icon.Visible = false;
        _icon.Dispose();
        _currentIcon?.Dispose();
    }
}

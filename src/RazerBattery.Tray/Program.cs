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

    // Single place that decides the next poll delay, so it can later be made dynamic (e.g. per focused app).
    private Func<TimeSpan> PollInterval => () => TimeSpan.FromSeconds(Math.Max(5, _settings.PollSeconds));

    public TrayApp()
    {
        _settings = AppSettings.Load(SettingsPath);
        _calibrator = new BatteryCalibrator(_settings);

        var menu = new ContextMenuStrip();
        menu.Items.Add("Refresh now", null, (_, _) => Poll());
        menu.Items.Add("Edit settings.json", null, (_, _) => Process.Start(new ProcessStartInfo(SettingsPath) { UseShellExecute = true }));
        menu.Items.Add("Reload settings", null, (_, _) => Reload());
        _startup.Checked = IsStartupEnabled();
        _startup.Click += (_, _) => ToggleStartup();
        menu.Items.Add(_startup);
        menu.Items.Add(new ToolStripSeparator());
        menu.Items.Add("Exit", null, (_, _) => Application.Exit());
        _icon.ContextMenuStrip = menu;

        _timer.Tick += (_, _) => Poll();
        Poll();
    }

    private void Reload()
    {
        _settings = AppSettings.Load(SettingsPath);
        _calibrator = new BatteryCalibrator(_settings);
        Poll();
    }

    private void Poll()
    {
        _timer.Stop();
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
            if (_settings.LogCsv)
                File.AppendAllText(LogPath, $"{DateTime.Now:o},{reading.RawPercent:0.0},{result.Percent:0},{reading.Charging}\n");
        }
        catch (Exception ex)
        {
            Show("!", Color.Gray, $"Battery read failed: {ex.Message}");
        }
        finally
        {
            _timer.Interval = (int)PollInterval().TotalMilliseconds;
            _timer.Start();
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

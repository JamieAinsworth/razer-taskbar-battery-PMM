using System.Runtime.InteropServices;
using Microsoft.Win32;
using RazerBattery.Core;

namespace RazerBattery.Tray;

/// <summary>Windows 11 style flyout shown above the taskbar on tray left-click: battery readout and polling-rate buttons.</summary>
internal sealed class FlyoutForm : Form
{
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attr, ref int value, int size);

    private readonly bool _dark = IsDarkTheme();
    private readonly Color _fg, _subFg, _bg, _border, _button;
    private readonly Color _accent = AccentColor();

    private static Color AccentColor()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\DWM");
        if (key?.GetValue("AccentColor") is int abgr)
            return Color.FromArgb(abgr & 0xFF, (abgr >> 8) & 0xFF, (abgr >> 16) & 0xFF);
        return Color.FromArgb(0, 120, 212);
    }
    private readonly Label _percent;
    private readonly Label _detail;
    private readonly Label _status;
    private readonly Dictionary<int, Button> _buttons = new();

    private static bool IsDarkTheme()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is int v && v == 0;
    }

    private int S(int px) => (int)Math.Round(px * DeviceDpi / 96.0);

    public FlyoutForm(Action<int> onRatePicked, Action onManageRules)
    {
        (_bg, _fg, _subFg, _border, _button) = _dark
            ? (Color.FromArgb(44, 44, 44), Color.White, Color.FromArgb(170, 170, 170), Color.FromArgb(70, 70, 70), Color.FromArgb(58, 58, 58))
            : (Color.FromArgb(243, 243, 243), Color.FromArgb(26, 26, 26), Color.FromArgb(96, 96, 96), Color.FromArgb(210, 210, 210), Color.White);

        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = _bg;
        ForeColor = _fg;
        Font = new Font("Segoe UI Variable Text", 9.5f);
        Padding = new Padding(S(16));
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        var width = S(288);
        Label Text(string t, Color c, Font? f = null) => new()
        {
            Text = t, ForeColor = c, Font = f ?? Font, AutoSize = true, MaximumSize = new Size(width, 0), Margin = new Padding(0, 0, 0, S(2)),
        };

        _percent = Text("--", _fg, new Font("Segoe UI Variable Display", 30f, FontStyle.Bold));
        _detail = Text("", _subFg);
        _status = Text("", Color.IndianRed);

        var panel = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, BackColor = Color.Transparent };
        panel.Controls.Add(Text("Razer Viper V4 Pro", _subFg));
        panel.Controls.Add(_percent);
        panel.Controls.Add(_detail);

        var header = Text("Mouse polling rate", _fg, new Font(Font, FontStyle.Bold));
        header.Margin = new Padding(0, S(16), 0, S(6));
        panel.Controls.Add(header);

        var row = new TableLayoutPanel { ColumnCount = MouseRates.MenuRates.Length, RowCount = 1, Width = width, Height = S(36), Margin = new Padding(0) };
        for (var i = 0; i < row.ColumnCount; i++) row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / row.ColumnCount));
        foreach (var hz in MouseRates.MenuRates)
        {
            var rate = hz;
            var b = new Button
            {
                Text = $"{rate} Hz", Dock = DockStyle.Fill, FlatStyle = FlatStyle.Flat, Margin = new Padding(S(2), 0, S(2), 0),
                Cursor = Cursors.Hand, UseVisualStyleBackColor = false, Font = new Font(Font.FontFamily, 9f),
            };
            b.FlatAppearance.BorderColor = _border;
            b.Click += (_, _) => onRatePicked(rate);
            _buttons[rate] = b;
            row.Controls.Add(b);
        }
        panel.Controls.Add(row);

        var note = Text("Game rules override this while a listed game is focused.", _subFg, new Font(Font.FontFamily, 8.5f));
        note.Margin = new Padding(0, S(8), 0, 0);
        panel.Controls.Add(note);
        var rules = new LinkLabel { Text = "Choose games that override the rate...", AutoSize = true, Margin = new Padding(0, S(10), 0, 0), LinkColor = _accent, ActiveLinkColor = _accent };
        rules.LinkClicked += (_, _) => onManageRules();
        panel.Controls.Add(rules);
        panel.Controls.Add(_status);
        Controls.Add(panel);
    }

    protected override CreateParams CreateParams
    {
        get
        {
            var cp = base.CreateParams;
            cp.ExStyle |= 0x80; // WS_EX_TOOLWINDOW: keep out of Alt-Tab
            return cp;
        }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        var round = 2; // DWMWCP_ROUND
        DwmSetWindowAttribute(Handle, 33, ref round, sizeof(int));
        var dark = _dark ? 1 : 0;
        DwmSetWindowAttribute(Handle, 20, ref dark, sizeof(int));
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(_border);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }

    public void UpdateState(CalibratedBattery? battery, int? currentHz, string? rateError)
    {
        _percent.Text = battery is null ? "--" : $"{battery.Percent:0}%";
        _percent.ForeColor = battery is null ? _subFg : battery.Charging ? _accent
            : battery.Percent <= 15 ? Color.IndianRed : battery.Percent <= 35 ? Color.DarkOrange : _fg;
        _detail.Text = battery?.Detail() ?? "No reading yet";
        foreach (var (hz, b) in _buttons)
        {
            var on = hz == currentHz;
            b.BackColor = on ? _accent : _button;
            b.ForeColor = on ? Color.White : _fg;
            b.FlatAppearance.BorderColor = on ? _accent : _border;
        }
        _status.Text = rateError is null ? "" : $"Rate error: {rateError}";
    }

    /// <summary>Bottom-right of the working area, i.e. just above the taskbar like Windows' own flyouts.</summary>
    public void ShowNearTray()
    {
        Show();
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        var margin = S(12);
        Location = new Point(area.Right - Width - margin, area.Bottom - Height - margin);
        Activate();
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        Close();
    }
}

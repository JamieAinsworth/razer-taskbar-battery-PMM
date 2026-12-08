using RazerBattery.Core;

namespace RazerBattery.Tray;

/// <summary>Windows 11 style flyout shown above the taskbar on tray left-click: battery readout and polling-rate buttons.</summary>
internal sealed class FlyoutForm : Form
{
    private readonly Label _percent;
    private readonly Label _state;
    private readonly Label _detail;
    private readonly Label _status;
    private readonly BatteryBar _bar = new() { Dock = DockStyle.Top };
    private readonly Dictionary<int, FluentButton> _buttons = new();

    private int S(int px) => (int)Math.Round(px * DeviceDpi / 96.0);

    public FlyoutForm(Action<int> onRatePicked, Action onManageRules)
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Theme.Bg;
        ForeColor = Theme.Fg;
        Font = Theme.Text(9.5f);
        Padding = new Padding(S(20));
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        var width = S(300);
        Label Make(string text, Color color, Font? font = null, int top = 0)
        {
            var l = new Label
            {
                Text = text, ForeColor = color, Font = font ?? Font, AutoSize = false, Width = width,
                TextAlign = ContentAlignment.TopCenter, Margin = new Padding(0, top, 0, 0),
            };
            Fit(l);
            return l;
        }

        _percent = Make("--", Theme.Fg, Theme.Display(32));
        _state = Make("", Theme.Sub);
        _detail = Make("", Theme.Sub, Theme.Text(9f));
        _status = Make("", Theme.Bad, Theme.Text(9f), S(8));
        _bar.Width = width;
        _bar.Margin = new Padding(0, S(8), 0, S(8));

        var panel = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false, BackColor = Theme.Bg };
        panel.Controls.Add(Make("Razer Viper V4 Pro", Theme.Sub, Theme.Text(9f)));

        panel.Controls.Add(_percent);
        panel.Controls.Add(_state);
        panel.Controls.Add(_bar);
        panel.Controls.Add(_detail);

        panel.Controls.Add(Make("Mouse polling rate (Hz)", Theme.Fg, Theme.Text(10f, FontStyle.Bold), S(20)));
        var row = new TableLayoutPanel
        {
            ColumnCount = MouseRates.MenuRates.Length, RowCount = 1, Width = width, Height = S(36),
            Margin = new Padding(0, S(8), 0, 0), BackColor = Theme.Bg,
        };
        for (var i = 0; i < row.ColumnCount; i++) row.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / row.ColumnCount));
        foreach (var hz in MouseRates.MenuRates)
        {
            var rate = hz;
            var b = new FluentButton { Text = $"{rate}", Dock = DockStyle.Fill, Margin = new Padding(S(3), 0, S(3), 0) };
            b.Click += (_, _) => onRatePicked(rate);
            _buttons[rate] = b;
            row.Controls.Add(b);
        }
        panel.Controls.Add(row);
        panel.Controls.Add(Make("Games you choose override this while focused.", Theme.Sub, Theme.Text(8.5f), S(6)));
        panel.Controls.Add(_status);

        var rules = new FluentButton { Text = "Choose games...", Width = width, Height = S(36), Margin = new Padding(0, S(16), 0, 0) };
        rules.Click += (_, _) => onManageRules();
        panel.Controls.Add(rules);
        panel.Location = new Point(S(20), S(20));
        Controls.Add(panel);
    }

    private static void Fit(Label l)
    {
        l.Height = l.Text.Length == 0 ? 0 : TextRenderer.MeasureText(l.Text, l.Font, new Size(l.Width, 0), TextFormatFlags.WordBreak).Height + 2;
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
        Theme.ApplyWindowChrome(Handle);
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var pen = new Pen(Theme.Border);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }

    public void UpdateState(CalibratedBattery? battery, int? currentHz, string? rateError)
    {
        _percent.Text = battery is null ? "--" : $"{battery.Percent:0}%";
        _state.Text = battery is null ? "" : battery.Charging ? "Charging" : "";
        _detail.Text = battery?.Detail() ?? "No reading yet";
        _bar.Percent = battery?.Percent ?? 0;
        _bar.Fill = battery is null ? Theme.Sub : battery.Charging ? Theme.Accent
            : battery.Percent <= 15 ? Theme.Bad : battery.Percent <= 35 ? Theme.Warn : Theme.Good;
        _bar.Invalidate();
        foreach (var (hz, b) in _buttons) b.SetSelected(hz == currentHz);
        _status.Text = rateError is null ? "" : $"Rate error: {rateError}";
        foreach (var l in new[] { _percent, _state, _detail, _status }) Fit(l);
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

using RazerBattery.Core;

namespace RazerBattery.Tray;

/// <summary>Small borderless popup shown near the tray on left-click: battery readout and polling-rate buttons.</summary>
internal sealed class FlyoutForm : Form
{
    private readonly Label _percent = new() { Font = new Font("Segoe UI", 28f, FontStyle.Bold), AutoSize = true };
    private readonly Label _detail = new() { AutoSize = true, MaximumSize = new Size(260, 0) };
    private readonly Label _status = new() { AutoSize = true, ForeColor = Color.DimGray, MaximumSize = new Size(260, 0) };
    private readonly Dictionary<int, Button> _buttons = new();

    public FlyoutForm(Action<int> onRatePicked)
    {
        FormBorderStyle = FormBorderStyle.None;
        ShowInTaskbar = false;
        TopMost = true;
        StartPosition = FormStartPosition.Manual;
        BackColor = Color.White;
        Padding = new Padding(12);
        AutoSize = true;
        AutoSizeMode = AutoSizeMode.GrowAndShrink;

        var panel = new FlowLayoutPanel { FlowDirection = FlowDirection.TopDown, AutoSize = true, WrapContents = false };
        panel.Controls.Add(new Label { Text = "Razer Viper V4 Pro", AutoSize = true, ForeColor = Color.DimGray });
        panel.Controls.Add(_percent);
        panel.Controls.Add(_detail);
        panel.Controls.Add(new Label { Text = "Mouse polling rate", AutoSize = true, Margin = new Padding(3, 12, 3, 3) });

        var row = new FlowLayoutPanel { AutoSize = true, WrapContents = false };
        foreach (var hz in MouseRates.MenuRates)
        {
            var rate = hz;
            var b = new Button { Text = $"{rate}", Width = 58, Height = 32, FlatStyle = FlatStyle.Flat, Tag = rate };
            b.Click += (_, _) => onRatePicked(rate);
            _buttons[rate] = b;
            row.Controls.Add(b);
        }
        panel.Controls.Add(row);
        panel.Controls.Add(new Label { Text = "Hz. Game rules override while a listed game is focused.", AutoSize = true, ForeColor = Color.DimGray, MaximumSize = new Size(260, 0) });
        panel.Controls.Add(_status);
        Controls.Add(panel);
    }

    public void UpdateState(CalibratedBattery? battery, int? currentHz, string? rateError)
    {
        _percent.Text = battery is null ? "--" : $"{battery.Percent:0}%";
        _percent.ForeColor = battery is null ? Color.Gray : battery.Charging ? Color.DodgerBlue
            : battery.Percent <= 15 ? Color.IndianRed : battery.Percent <= 35 ? Color.DarkOrange : Color.SeaGreen;
        _detail.Text = battery?.Detail() ?? "No reading yet";
        foreach (var (hz, b) in _buttons)
        {
            var on = hz == currentHz;
            b.BackColor = on ? Color.DodgerBlue : Color.WhiteSmoke;
            b.ForeColor = on ? Color.White : Color.Black;
        }
        _status.Text = rateError is null ? "" : $"Rate error: {rateError}";
    }

    public void ShowNearTray()
    {
        Show();
        var area = Screen.FromPoint(Cursor.Position).WorkingArea;
        Location = new Point(area.Right - Width - 8, area.Bottom - Height - 8);
        Activate();
    }

    protected override void OnDeactivate(EventArgs e)
    {
        base.OnDeactivate(e);
        Close();
    }

    protected override bool ShowWithoutActivation => false;
}

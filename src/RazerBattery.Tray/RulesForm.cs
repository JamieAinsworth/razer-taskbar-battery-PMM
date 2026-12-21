using System.Diagnostics;
using RazerBattery.Core;

namespace RazerBattery.Tray;

/// <summary>Pick running apps and the mouse polling rate to use while each one is focused.</summary>
internal sealed class RulesForm : Form
{
    private readonly AppSettings _settings;
    private readonly Action _save;
    private readonly ListView _processes = new() { View = View.Details, MultiSelect = false, HideSelection = false, Dock = DockStyle.Fill };
    private readonly ListView _rules = new() { View = View.Details, MultiSelect = false, HideSelection = false, Dock = DockStyle.Fill };
    private readonly TextBox _filter = new() { PlaceholderText = "Search running apps", BorderStyle = BorderStyle.FixedSingle, Dock = DockStyle.Fill };
    private readonly Dictionary<int, FluentButton> _rateButtons = new();
    private int _hz = 8000;
    private Bitmap? _backdrop;

    private int S(int px) => (int)Math.Round(px * DeviceDpi / 96.0);

    public RulesForm(AppSettings settings, Action save)
    {
        _settings = settings;
        _save = save;
        Text = "Game polling-rate rules";
        StartPosition = FormStartPosition.CenterScreen;
        BackColor = Theme.Bg;
        DoubleBuffered = true;
        Opacity = 0; // hidden until the blurred backdrop has been captured
        ForeColor = Theme.Fg;
        Font = Theme.Text(10f);
        Padding = new Padding(S(20));
        MinimumSize = new Size(S(720), S(460));
        Size = new Size(S(820), S(540));

        _filter.BackColor = Theme.Control;
        _filter.ForeColor = Theme.Fg;
        _filter.Margin = new Padding(0, 0, S(8), 0);
        _filter.TextChanged += (_, _) => LoadProcesses();

        Theme.StyleList(_processes);
        Theme.StyleList(_rules);
        _processes.Columns.Add("App", S(150));
        _processes.Columns.Add("Window", S(260));
        _rules.Columns.Add("Game", S(190));
        _rules.Columns.Add("Rate", S(90));
        _processes.DoubleClick += (_, _) => AddSelected();

        var title = new Label { Text = "Game polling-rate rules", Font = Theme.Text(15f, FontStyle.Bold), AutoSize = true, Dock = DockStyle.Top };
        var sub = new Label
        {
            Text = "The mouse switches to the chosen rate only while the game is the focused window, then goes back.",
            ForeColor = Theme.Sub, AutoSize = true, Dock = DockStyle.Top, Padding = new Padding(0, S(2), 0, S(14)),
        };

        // Left: running apps
        var search = new TableLayoutPanel { ColumnCount = 2 };
        search.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        search.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, S(90)));
        var refresh = new FluentButton { Text = "Refresh", Dock = DockStyle.Fill, Margin = new Padding(0) };
        refresh.Click += (_, _) => LoadProcesses();
        search.Controls.Add(_filter, 0, 0);
        search.Controls.Add(refresh, 1, 0);

        var rateRow = new TableLayoutPanel { ColumnCount = MouseRates.MenuRates.Length };
        for (var i = 0; i < rateRow.ColumnCount; i++) rateRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100f / rateRow.ColumnCount));
        foreach (var hz in MouseRates.MenuRates)
        {
            var rate = hz;
            var b = new FluentButton { Text = $"{rate} Hz", Dock = DockStyle.Fill, Margin = new Padding(0, 0, S(6), 0) };
            b.Click += (_, _) => { _hz = rate; UpdateRateButtons(); };
            _rateButtons[rate] = b;
            rateRow.Controls.Add(b);
        }
        UpdateRateButtons();

        var add = new FluentButton { Text = "Add selected app", Margin = new Padding(0) };
        add.Click += (_, _) => AddSelected();
        var browse = new FluentButton { Text = "Browse for .exe...", Subtle = true };
        browse.Click += (_, _) => BrowseExe();

        var left = Card("Running apps",
            (search, S(36)), (_processes, 0), (Caption("Rate to use while focused:"), -1), (rateRow, S(36)), (add, S(36)), (browse, S(36)));

        var remove = new FluentButton { Text = "Remove selected rule", Dock = DockStyle.Fill, Margin = new Padding(0) };
        remove.Click += (_, _) => RemoveSelected();
        var right = Card("Your rules", (_rules, 0), (remove, S(36)));
        var split = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2 };
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
        left.Margin = new Padding(0, 0, S(8), 0);
        right.Margin = new Padding(S(8), 0, 0, 0);
        split.Controls.Add(left, 0, 0);
        split.Controls.Add(right, 1, 0);

        Controls.Add(split);
        Controls.Add(sub);
        Controls.Add(title);

        MakeTransparent(this);
        LoadProcesses();
        LoadRules();
    }

    private static void MakeTransparent(Control parent)
    {
        foreach (Control c in parent.Controls)
        {
            if (c is Label or TableLayoutPanel or GlassPanel) c.BackColor = Color.Transparent;
            MakeTransparent(c);
        }
    }

    // Card with a heading followed by rows: height > 0 fixed, 0 = fill, -1 = auto.
    private Panel Card(string heading, params (Control control, int height)[] rows)
    {
        var p = new GlassPanel { Dock = DockStyle.Fill, Padding = new Padding(S(14)) };
        var table = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1 };
        table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        table.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        table.Controls.Add(new Label { Text = heading, Font = Theme.Text(10.5f, FontStyle.Bold), AutoSize = true, ForeColor = Theme.Fg, Margin = new Padding(0, 0, 0, S(10)) });
        foreach (var (control, height) in rows)
        {
            table.RowStyles.Add(height > 0 ? new RowStyle(SizeType.Absolute, height + S(8))
                : height == 0 ? new RowStyle(SizeType.Percent, 100) : new RowStyle(SizeType.AutoSize));
            control.Dock = DockStyle.Fill;
            control.Margin = new Padding(0, 0, 0, height > 0 ? S(8) : 0);
            table.Controls.Add(control);
        }
        p.Controls.Add(table);
        return p;
    }

    private Control Caption(string text) => new Label { Text = text, ForeColor = Theme.Sub, AutoSize = true, Margin = new Padding(0, S(8), 0, S(6)) };
    private void UpdateRateButtons()
    {
        foreach (var (hz, b) in _rateButtons) b.SetSelected(hz == _hz);
    }

    private void LoadProcesses()
    {
        var filter = _filter.Text.Trim();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var items = new List<ListViewItem>();
        foreach (var p in Process.GetProcesses())
        {
            try
            {
                if (p.MainWindowHandle == IntPtr.Zero || string.IsNullOrWhiteSpace(p.MainWindowTitle)) continue;
                if (!seen.Add(p.ProcessName)) continue;
                if (filter.Length > 0 && !p.ProcessName.Contains(filter, StringComparison.OrdinalIgnoreCase)
                    && !p.MainWindowTitle.Contains(filter, StringComparison.OrdinalIgnoreCase)) continue;
                items.Add(new ListViewItem(new[] { p.ProcessName, p.MainWindowTitle }));
            }
            catch { /* process exited or access denied */ }
            finally { p.Dispose(); }
        }
        _processes.BeginUpdate();
        _processes.Items.Clear();
        _processes.Items.AddRange(items.OrderBy(i => i.Text, StringComparer.OrdinalIgnoreCase).ToArray());
        _processes.EndUpdate();
    }

    private void LoadRules()
    {
        _rules.Items.Clear();
        foreach (var r in _settings.MouseRateRules)
            _rules.Items.Add(new ListViewItem(new[] { r.Process, $"{r.Hz} Hz" }));
    }

    private void AddSelected()
    {
        if (_processes.SelectedItems.Count == 0) return;
        MouseRates.AddOrUpdateRule(_settings, _processes.SelectedItems[0].Text, _hz);
        _save();
        LoadRules();
    }

    private void BrowseExe()
    {
        using var dlg = new OpenFileDialog { Filter = "Programs (*.exe)|*.exe", Title = "Pick the game's executable" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        MouseRates.AddOrUpdateRule(_settings, Path.GetFileNameWithoutExtension(dlg.FileName), _hz);
        _save();
        LoadRules();
    }

    private void RemoveSelected()
    {
        if (_rules.SelectedItems.Count == 0) return;
        MouseRates.RemoveRule(_settings, _rules.SelectedItems[0].Text);
        _save();
        LoadRules();
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        Theme.ApplyWindowChrome(Handle);
    }

    protected override void OnShown(EventArgs e)
    {
        base.OnShown(e);
        CaptureBackdrop();
        Opacity = 1;
    }

    // Blur of the area behind the window at open time. It moves with the window (no repaint while dragging), which keeps dragging smooth.
    private void CaptureBackdrop()
    {
        var area = new Rectangle(PointToScreen(Point.Empty), ClientSize);
        _backdrop?.Dispose();
        _backdrop = Backdrop.Capture(area, Screen.FromControl(this).Bounds, S(60), 25f * DeviceDpi / 96f);
        _tint = TintFor(_backdrop);
        Invalidate(true);
    }

    private Color _tint = Theme.GlassTint;

    private static Color TintFor(Bitmap? b)
    {
        if (b is null) return Theme.GlassTint;
        var g = Theme.Dark ? Backdrop.DarkTintGray : Backdrop.LightTintGray;
        return Color.FromArgb(Backdrop.TintAlpha(b, Theme.Dark, Theme.GlassTint.A), g, g, g);
    }

    protected override void OnPaintBackground(PaintEventArgs e)
    {
        base.OnPaintBackground(e);
        if (_backdrop is null) return;
        e.Graphics.DrawImage(_backdrop, ClientRectangle); // stretched if the window is resized
        using var tint = new SolidBrush(_tint);
        e.Graphics.FillRectangle(tint, ClientRectangle);
    }

    protected override void Dispose(bool disposing)
    {
        if (disposing) _backdrop?.Dispose();
        base.Dispose(disposing);
    }
}

/// <summary>See-through card: a faint white overlay and border over the glass backdrop.</summary>
internal sealed class GlassPanel : Panel
{
    public GlassPanel()
    {
        SetStyle(ControlStyles.SupportsTransparentBackColor | ControlStyles.ResizeRedraw, true);
        BackColor = Color.Transparent;
    }

    protected override void OnPaint(PaintEventArgs e)
    {
        base.OnPaint(e);
        using var fill = new SolidBrush(Theme.Dark ? Color.FromArgb(22, 255, 255, 255) : Color.FromArgb(120, 255, 255, 255));
        e.Graphics.FillRectangle(fill, ClientRectangle);
        using var pen = new Pen(Theme.CtlBorder);
        e.Graphics.DrawRectangle(pen, 0, 0, Width - 1, Height - 1);
    }
}

using System.Diagnostics;
using RazerBattery.Core;

namespace RazerBattery.Tray;

/// <summary>Pick running apps and the mouse polling rate to use while each one is focused.</summary>
internal sealed class RulesForm : Form
{
    private readonly AppSettings _settings;
    private readonly Action _save;
    private readonly ListView _processes = new() { View = View.Details, FullRowSelect = true, MultiSelect = false, Dock = DockStyle.Fill, HideSelection = false };
    private readonly ListView _rules = new() { View = View.Details, FullRowSelect = true, MultiSelect = false, Dock = DockStyle.Fill, HideSelection = false };
    private readonly ComboBox _hz = new() { DropDownStyle = ComboBoxStyle.DropDownList, Width = 90 };
    private readonly TextBox _filter = new() { PlaceholderText = "Filter running apps...", Dock = DockStyle.Fill };

    public RulesForm(AppSettings settings, Action save)
    {
        _settings = settings;
        _save = save;
        Text = "Game polling-rate rules";
        StartPosition = FormStartPosition.CenterScreen;
        Font = new Font("Segoe UI Variable Text", 9.5f);
        MinimumSize = new Size(Scale(640), Scale(420));
        Size = new Size(Scale(760), Scale(520));

        foreach (var hz in MouseRates.MenuRates) _hz.Items.Add(hz);
        _hz.SelectedItem = 8000;

        _processes.Columns.Add("Running app", Scale(150));
        _processes.Columns.Add("Window title", Scale(200));
        _rules.Columns.Add("App", Scale(170));
        _rules.Columns.Add("Polling rate", Scale(100));

        var refresh = new Button { Text = "Refresh", AutoSize = true };
        var browse = new Button { Text = "Browse...", AutoSize = true };
        browse.Click += (_, _) => BrowseExe();
        var add = new Button { Text = "Add rule", AutoSize = true };
        var remove = new Button { Text = "Remove rule", AutoSize = true };
        refresh.Click += (_, _) => LoadProcesses();
        add.Click += (_, _) => AddSelected();
        remove.Click += (_, _) => RemoveSelected();
        _processes.DoubleClick += (_, _) => AddSelected();
        _filter.TextChanged += (_, _) => LoadProcesses();

        var top = new TableLayoutPanel { Dock = DockStyle.Top, AutoSize = true, ColumnCount = 2 };
        top.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        top.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        top.Controls.Add(_filter, 0, 0);
        top.Controls.Add(refresh, 1, 0);

        var addRow = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
        addRow.Controls.Add(new Label { Text = "Polling rate while focused:", AutoSize = true, Margin = new Padding(3, 7, 3, 3) });
        addRow.Controls.Add(_hz);
        addRow.Controls.Add(add);
        addRow.Controls.Add(browse);

        var left = new Panel { Dock = DockStyle.Fill, Padding = new Padding(Scale(8)) };
        left.Controls.Add(_processes);
        left.Controls.Add(addRow);
        left.Controls.Add(top);

        var right = new Panel { Dock = DockStyle.Fill, Padding = new Padding(Scale(8)) };
        var rightRow = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
        rightRow.Controls.Add(remove);
        right.Controls.Add(_rules);
        right.Controls.Add(rightRow);
        right.Controls.Add(new Label { Text = "Rules (override the default rate while the app is focused)", Dock = DockStyle.Top, AutoSize = true, Padding = new Padding(0, 0, 0, Scale(6)) });

        var split = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2 };
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 58));
        split.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 42));
        split.Controls.Add(left, 0, 0);
        split.Controls.Add(right, 1, 0);
        Controls.Add(split);

        LoadProcesses();
        LoadRules();
    }

    private int Scale(int px) => (int)Math.Round(px * DeviceDpi / 96.0);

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
        if (_processes.SelectedItems.Count == 0 || _hz.SelectedItem is not int hz) return;
        MouseRates.AddOrUpdateRule(_settings, _processes.SelectedItems[0].Text, hz);
        _save();
        LoadRules();
    }

    private void BrowseExe()
    {
        if (_hz.SelectedItem is not int hz) return;
        using var dlg = new OpenFileDialog { Filter = "Programs (*.exe)|*.exe", Title = "Pick the game's executable" };
        if (dlg.ShowDialog(this) != DialogResult.OK) return;
        MouseRates.AddOrUpdateRule(_settings, Path.GetFileNameWithoutExtension(dlg.FileName), hz);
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
}

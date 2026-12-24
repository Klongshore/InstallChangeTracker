using InstallChangeTracker.Core.Diffing;
using InstallChangeTracker.Core.Model;

namespace InstallChangeTracker.App.Ui;

internal sealed class SettingsForm : Form
{
    private readonly AppServices _app;
    private readonly RadioButton _manual = new() { Text = "Manual: it only starts when something asks for it (safer)", AutoSize = true };
    private readonly RadioButton _disabled = new() { Text = "Disabled: it can't start at all", AutoSize = true };
    private readonly CheckBox _restorePoint = new() { Text = "Offer a System Restore point before every undo", AutoSize = true };
    private readonly ListBox _rules = new() { Dock = DockStyle.Fill, IntegralHeight = false };
    private readonly TextBox _installers = new() { Dock = DockStyle.Fill, PlaceholderText = "e.g. myapp-x64, portable_setup" };

    public SettingsForm(AppServices app)
    {
        _app = app;
        Text = "Settings";
        Icon = AppServices.AppIcon;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        Size = new Size(640, 560);
        MinimizeBox = MaximizeBox = false;
        Padding = new Padding(12);

        _manual.Checked = app.Settings.NewServiceStartType != ServiceStartType.Disabled;
        _disabled.Checked = !_manual.Checked;
        _restorePoint.Checked = app.Settings.CreateRestorePoint;
        _installers.Text = string.Join(", ", app.Settings.ExtraInstallerNames);
        foreach (var rule in app.Settings.IgnoreRules)
        {
            _rules.Items.Add(new RuleItem(rule));
        }

        var layout = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1 };
        void Heading(string text) => layout.Controls.Add(new Label { Text = text, AutoSize = true, Font = new Font(SystemFonts.MessageBoxFont!, FontStyle.Bold), Padding = new Padding(0, 8, 0, 2) });

        Heading("When undoing a service an installer added, set it to");
        layout.Controls.Add(_manual);
        layout.Controls.Add(_disabled);
        Heading("Safety");
        layout.Controls.Add(_restorePoint);
        Heading("Hidden changes (ignore rules)");
        var removeRule = new Button { Text = "Remove selected rule", AutoSize = true };
        removeRule.Click += (_, _) =>
        {
            if (_rules.SelectedItem is not null)
            {
                _rules.Items.Remove(_rules.SelectedItem);
            }
        };
        layout.Controls.Add(_rules);
        layout.Controls.Add(removeRule);
        Heading("Extra installer names for watch mode (comma separated, without .exe)");
        layout.Controls.Add(_installers);
        var dataFolder = new LinkLabel { Text = $"Data folder: {app.Store.Root}", AutoSize = true, Padding = new Padding(0, 8, 0, 0) };
        dataFolder.LinkClicked += (_, _) => AppServices.ShowInExplorer(app.Store.Root);
        layout.Controls.Add(dataFolder);
        for (var i = 0; i < layout.Controls.Count; i++)
        {
            layout.RowStyles.Add(new RowStyle(layout.Controls[i] == _rules ? SizeType.Percent : SizeType.AutoSize, 100));
        }

        var ok = new Button { Text = "Save", AutoSize = true };
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.RightToLeft };
        buttons.Controls.AddRange([cancel, ok]);
        ok.Click += (_, _) => Save();
        AcceptButton = ok;
        CancelButton = cancel;

        Controls.Add(layout);
        Controls.Add(buttons);
    }

    private void Save()
    {
        var s = _app.Settings;
        s.NewServiceStartType = _disabled.Checked ? ServiceStartType.Disabled : ServiceStartType.Manual;
        s.CreateRestorePoint = _restorePoint.Checked;
        s.IgnoreRules = _rules.Items.Cast<RuleItem>().Select(r => r.Rule).ToList();
        s.ExtraInstallerNames = _installers.Text
            .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(n => n.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? n[..^4] : n)
            .ToList();
        _app.SaveSettings();
        DialogResult = DialogResult.OK;
        Close();
    }

    private sealed record RuleItem(IgnoreRule Rule)
    {
        public override string ToString() =>
            $"{(Rule.Category is { } c ? ItemCategoryNames.Plural(c) : "Anything")}: {Rule.Pattern}";
    }
}

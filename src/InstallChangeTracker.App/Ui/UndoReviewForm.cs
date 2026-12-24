using InstallChangeTracker.Core.Model;
using InstallChangeTracker.Core.Undo;

namespace InstallChangeTracker.App.Ui;

/// <summary>Shows exactly what undo will change and asks for a clear yes before anything is touched.</summary>
internal sealed class UndoReviewForm : Form
{
    private readonly CheckBox _restorePoint = new() { Text = "Create a System Restore point first (recommended)", AutoSize = true, Checked = true };
    private readonly CheckBox _understand = new() { AutoSize = true };
    private readonly Button _go = new() { AutoSize = true, Enabled = false };

    public UndoReviewForm(AppServices app, IReadOnlyList<UndoProposal> chosen)
    {
        Text = "Review undo";
        Icon = AppServices.AppIcon;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        Size = new Size(820, 560);
        MinimizeBox = false;
        Padding = new Padding(12);

        var steps = UndoPlanner.Steps(chosen);
        var needsAdmin = steps.Any(s => s.NeedsAdmin);
        _restorePoint.Checked = app.Settings.CreateRestorePoint;
        if (!app.IsElevated)
        {
            // Restore points need administrator rights.
            _restorePoint.Checked = false;
            _restorePoint.Enabled = false;
            _restorePoint.Text = "Create a System Restore point first (needs administrator)";
        }

        var intro = new Label
        {
            Dock = DockStyle.Top,
            AutoSize = true,
            MaximumSize = new Size(780, 0),
            Padding = new Padding(0, 0, 0, 8),
            Text = $"These {steps.Count} change{(steps.Count == 1 ? "" : "s")} will be made. Before any of them, a backup of every registry key " +
                   "and scheduled task they touch is saved, and each change is recorded so you can put it back later from Undo history. " +
                   "No program files are deleted.",
        };

        var list = new ListView { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HeaderStyle = ColumnHeaderStyle.Nonclickable };
        list.Columns.Add("Change to make", 360);
        list.Columns.Add("Admin", 55);
        list.Columns.Add("Exactly what", 360);
        foreach (var step in steps)
        {
            list.Items.Add(new ListViewItem([step.Description, step.NeedsAdmin ? "Yes" : "", Exactly(step)]));
        }

        var bottom = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true, FlowDirection = FlowDirection.TopDown, WrapContents = false };
        bottom.Controls.Add(_restorePoint);
        if (needsAdmin && !app.IsElevated)
        {
            var warn = new Label
            {
                AutoSize = true,
                MaximumSize = new Size(780, 0),
                ForeColor = Color.FromArgb(207, 34, 46),
                Text = "Some of these changes need administrator rights. Restart the app as administrator (toolbar button), then review again. " +
                       "Your snapshots are kept.",
            };
            bottom.Controls.Add(warn);
        }

        _understand.Text = "I've read the list and want these changes made";
        bottom.Controls.Add(_understand);

        _go.Text = $"Make {steps.Count} change{(steps.Count == 1 ? "" : "s")}";
        var cancel = new Button { Text = "Cancel", DialogResult = DialogResult.Cancel, AutoSize = true };
        var buttons = new FlowLayoutPanel { AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
        buttons.Controls.AddRange([_go, cancel]);
        bottom.Controls.Add(buttons);

        var canRun = steps.Count > 0 && (!needsAdmin || app.IsElevated);
        _understand.Enabled = canRun;
        _understand.CheckedChanged += (_, _) => _go.Enabled = canRun && _understand.Checked;
        _go.Click += (_, _) =>
        {
            DialogResult = DialogResult.OK;
            Close();
        };
        CancelButton = cancel;

        Controls.Add(list);
        Controls.Add(intro);
        Controls.Add(bottom);
    }

    public bool CreateRestorePoint => _restorePoint.Enabled && _restorePoint.Checked;

    private static string Exactly(UndoStep step) => step.Kind switch
    {
        UndoStepKind.SetRegistryValue => $"Set {step.Value} to {Show(step.Data!)}",
        UndoStepKind.DeleteRegistryValue => $"Delete the value {step.Value}",
        UndoStepKind.RemovePathEntry => $"Remove \"{step.Text}\" from {step.Value}",
        UndoStepKind.SetServiceStartType => $"Service {step.Target}: start type {step.StartType}",
        UndoStepKind.SetTaskEnabled => $"Task {step.Target}: {(step.Enable == true ? "enable" : "disable")}",
        UndoStepKind.SetFirewallRuleEnabled => $"Firewall rule {step.Target}: {(step.Enable == true ? "enable" : "disable")}",
        _ => step.Kind.ToString(),
    };

    private static string Show(RegData data) => data.Kind switch
    {
        RegKind.Binary => $"binary {data.Data}",
        _ when data.Data.Length == 0 => "an empty string",
        _ => $"\"{data.Data}\"",
    };
}

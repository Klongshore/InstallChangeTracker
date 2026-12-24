using InstallChangeTracker.Core.Undo;

namespace InstallChangeTracker.App.Ui;

/// <summary>Lists past undo runs and puts one back on request.</summary>
internal sealed class HistoryForm : Form
{
    private readonly AppServices _app;
    private readonly MainForm _main;
    private readonly ListView _runs = new() { Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, MultiSelect = false, HideSelection = false };
    private readonly TextBox _details = new() { Dock = DockStyle.Bottom, Height = 160, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical };
    private readonly Button _revert = new() { Text = "Put these changes back…", AutoSize = true, Enabled = false };
    private readonly Button _backups = new() { Text = "Open backup folder", AutoSize = true, Enabled = false };

    public HistoryForm(AppServices app, MainForm main)
    {
        _app = app;
        _main = main;
        Text = "Undo history";
        Icon = AppServices.AppIcon;
        StartPosition = FormStartPosition.CenterParent;
        AutoScaleMode = AutoScaleMode.Dpi;
        Size = new Size(860, 540);
        Padding = new Padding(12);

        _runs.Columns.Add("When", 130);
        _runs.Columns.Add("What happened", 420);
        _runs.Columns.Add("Status", 220);

        var close = new Button { Text = "Close", DialogResult = DialogResult.Cancel, AutoSize = true };
        var buttons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
        buttons.Controls.AddRange([_revert, _backups, close]);
        CancelButton = close;

        Controls.Add(_runs);
        Controls.Add(_details);
        Controls.Add(buttons);

        _runs.SelectedIndexChanged += (_, _) => ShowSelected();
        _revert.Click += async (_, _) => await RevertAsync();
        _backups.Click += (_, _) =>
        {
            if (Selected?.BackupFolder is { } folder)
            {
                AppServices.ShowInExplorer(folder);
            }
        };
        Load += (_, _) => Fill();
    }

    private UndoJournal? Selected => _runs.SelectedItems.Count == 1 ? _runs.SelectedItems[0].Tag as UndoJournal : null;

    private void Fill()
    {
        _runs.Items.Clear();
        var journals = _app.Store.ListJournals();
        foreach (var j in journals)
        {
            var what = j.RevertOf is null
                ? string.Join("; ", j.Entries.Where(e => e.Outcome == StepOutcome.Done).Select(e => e.Step.Description))
                : "Put back an earlier undo";
            var status = j.RevertOf is not null ? j.Message
                : j.RevertedAt is { } at ? $"Put back {_app.Time(at)}"
                : j.Message;
            _runs.Items.Add(new ListViewItem([_app.Time(j.RanAt), what.Length == 0 ? "(nothing changed)" : what, status]) { Tag = j });
        }

        if (journals.Count == 0)
        {
            _details.Text = "Nothing has been undone yet.";
        }
    }

    private void ShowSelected()
    {
        var j = Selected;
        _revert.Enabled = j?.CanRevert == true;
        _backups.Enabled = j?.BackupFolder is not null;
        if (j is null)
        {
            return;
        }

        var lines = new List<string> { j.Message };
        lines.AddRange(j.Entries.Select(e => $"{e.Outcome}: {e.Step.Description}{(e.Error is null ? "" : $" ({e.Error})")}"));
        if (j.CanRevert)
        {
            lines.Add("");
            lines.Add("Putting back would:");
            lines.AddRange(j.Entries.Where(e => e.Outcome == StepOutcome.Done && e.Inverse is not null).Reverse().Select(e => "  • " + e.Inverse!.Description));
        }

        _details.Text = string.Join(Environment.NewLine, lines);
    }

    private async Task RevertAsync()
    {
        var j = Selected;
        if (j is null || !j.CanRevert)
        {
            return;
        }

        if (MessageBox.Show(this, "Put back everything this undo changed, as it was just before? The steps are listed below the list.",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
        {
            return;
        }

        var result = await _main.RunUndoAsync(runner => runner.Revert(j));
        if (result is null)
        {
            return;
        }

        if (result.Status == RunStatus.Finished)
        {
            _app.Store.SaveJournal(j); // Records when it was put back.
            _app.Store.SaveJournal(result);
        }

        UndoResultForm.Show(this, _app, result);
        Fill();
    }
}

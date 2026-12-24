using System.Diagnostics;
using InstallChangeTracker.Core.Diffing;
using InstallChangeTracker.Core.Model;
using InstallChangeTracker.Core.Reports;
using InstallChangeTracker.Core.Storage;
using InstallChangeTracker.Core.Undo;
using InstallChangeTracker.Core.Watching;

namespace InstallChangeTracker.App.Ui;

internal sealed class MainForm : Form
{
    private const string EmptyHint =
        "Take a \"before\" snapshot, install something, then take an \"after\" snapshot to see exactly what changed.\n" +
        "Or turn on \"Watch for installers\" and the app does both by itself.";

    private readonly AppServices _app;

    // Toolbar
    private readonly ToolStripButton _beforeButton = new("Take \"before\" snapshot") { ToolTipText = "Record the PC as it is now, before you install something." };
    private readonly ToolStripButton _afterButton = new("Take \"after\" snapshot and compare") { ToolTipText = "Record the PC now and compare it with the newest snapshot." };
    private readonly ToolStripButton _compareButton = new("Compare selected") { ToolTipText = "Compare the two snapshots selected on the left.", Enabled = false };
    private readonly ToolStripButton _watchButton = new("Watch for installers") { CheckOnClick = true, ToolTipText = "Snapshot automatically when an installer finishes." };
    private readonly ToolStripButton _historyButton = new("Undo history");
    private readonly ToolStripButton _settingsButton = new("Settings");
    private readonly ToolStripButton _adminButton = new("Restart as administrator") { Alignment = ToolStripItemAlignment.Right };
    private readonly ToolStripLabel _adminLabel = new() { Alignment = ToolStripItemAlignment.Right };

    // Left: snapshots
    private readonly ListView _snapshots = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, MultiSelect = true, ShowItemToolTips = true,
    };

    // Right: comparison
    private readonly Label _header = new() { Dock = DockStyle.Fill, AutoSize = true, Font = new Font(SystemFonts.MessageBoxFont!, FontStyle.Bold), Padding = new Padding(0, 4, 0, 4) };
    private readonly Label _warnings = new() { Dock = DockStyle.Fill, AutoSize = true, BackColor = Color.FromArgb(255, 248, 197), Padding = new Padding(6), Visible = false };
    private readonly TextBox _filter = new() { Dock = DockStyle.Fill, PlaceholderText = "Filter changes by name or detail" };
    private readonly CheckBox _hideReportOnly = new() { Text = "Only show what can be undone", AutoSize = true, Anchor = AnchorStyles.Left };
    private readonly ListView _changes = new()
    {
        Dock = DockStyle.Fill, View = View.Details, FullRowSelect = true, HideSelection = false, CheckBoxes = true, ShowItemToolTips = true,
    };
    private readonly TextBox _details = new() { Dock = DockStyle.Fill, Multiline = true, ReadOnly = true, ScrollBars = ScrollBars.Vertical, BackColor = SystemColors.Window };
    private readonly Button _toolButton = new() { AutoSize = true, Visible = false };
    private readonly Button _ignoreButton = new() { Text = "Hide changes like this…", AutoSize = true, Enabled = false };
    private readonly Button _exportButton = new() { Text = "Export report…", AutoSize = true, Enabled = false };
    private readonly Button _undoButton = new() { Text = "Review undo…", AutoSize = true, Enabled = false };
    private readonly Label _checkedLabel = new() { AutoSize = true, Anchor = AnchorStyles.Left, Padding = new Padding(0, 6, 0, 0) };

    // Status
    private readonly ToolStripStatusLabel _status = new() { Spring = true, TextAlign = ContentAlignment.MiddleLeft };
    private readonly ToolStripProgressBar _progress = new() { Style = ProgressBarStyle.Marquee, Visible = false };

    // Watch mode
    private readonly NotifyIcon _tray = new() { Text = "Install Change Tracker" };
    private readonly System.Windows.Forms.Timer _watchTimer = new() { Interval = 2000 };
    private InstallerWatcher? _watcher;
    private string? _baselineId;
    private WatchEvent? _pendingFinish;

    // Current comparison
    private Snapshot? _before;
    private Snapshot? _after;
    private SnapshotDiff? _diff;
    private readonly Dictionary<Change, UndoProposal> _proposals = [];
    private readonly HashSet<Change> _checked = [];
    private bool _populating;
    private bool _busy;

    public MainForm(AppServices app)
    {
        _app = app;
        Text = "Install Change Tracker";
        Icon = AppServices.AppIcon;
        _tray.Icon = AppServices.AppIcon;
        AutoScaleMode = AutoScaleMode.Dpi;
        StartPosition = FormStartPosition.CenterScreen;
        Size = new Size(1280, 800);
        MinimumSize = new Size(900, 560);

        BuildLayout();
        WireEvents();
        UpdateAdminState();
        RefreshSnapshots();
        ShowEmpty();
    }

    // ---------------------------------------------------------------- layout

    private void BuildLayout()
    {
        var tools = new ToolStrip { GripStyle = ToolStripGripStyle.Hidden, Padding = new Padding(6, 2, 6, 2), ImageScalingSize = new Size(16, 16) };
        tools.Items.AddRange([
            _beforeButton, _afterButton, new ToolStripSeparator(), _compareButton, new ToolStripSeparator(), _watchButton,
            new ToolStripSeparator(), _historyButton, _settingsButton, _adminButton, _adminLabel,
        ]);

        var statusStrip = new StatusStrip();
        statusStrip.Items.AddRange([_status, _progress]);

        _snapshots.Columns.Add("Snapshot", 200);
        _snapshots.Columns.Add("Taken", 120);
        _snapshots.Columns.Add("Items", 60, HorizontalAlignment.Right);
        _snapshots.Columns.Add("Admin", 55);
        var snapshotMenu = new ContextMenuStrip();
        snapshotMenu.Items.Add("Compare with newest", null, async (_, _) => await CompareWithNewestAsync());
        snapshotMenu.Items.Add("Rename…", null, (_, _) => RenameSelected());
        snapshotMenu.Items.Add("Delete", null, (_, _) => DeleteSelected());
        _snapshots.ContextMenuStrip = snapshotMenu;
        var left = new Panel { Dock = DockStyle.Fill, Padding = new Padding(6) };
        left.Controls.Add(_snapshots);
        left.Controls.Add(new Label { Text = "Snapshots", Dock = DockStyle.Top, AutoSize = true, Font = new Font(SystemFonts.MessageBoxFont!, FontStyle.Bold), Padding = new Padding(0, 4, 0, 4) });

        _changes.Columns.Add("Change", 80);
        _changes.Columns.Add("Name", 300);
        _changes.Columns.Add("Undo", 120);
        _changes.Columns.Add("Admin", 55);
        _changes.Columns.Add("Details", 520);

        var filterRow = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 2, AutoSize = true };
        filterRow.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
        filterRow.ColumnStyles.Add(new ColumnStyle(SizeType.AutoSize));
        filterRow.Controls.Add(_filter, 0, 0);
        filterRow.Controls.Add(_hideReportOnly, 1, 0);

        var detailButtons = new FlowLayoutPanel { Dock = DockStyle.Bottom, AutoSize = true };
        detailButtons.Controls.AddRange([_toolButton, _ignoreButton]);
        var detailPanel = new Panel { Dock = DockStyle.Fill };
        detailPanel.Controls.Add(_details);
        detailPanel.Controls.Add(detailButtons);

        var listSplit = new SplitContainer { Dock = DockStyle.Fill, Orientation = Orientation.Horizontal, SplitterDistance = 330 };
        listSplit.Panel1.Controls.Add(_changes);
        listSplit.Panel2.Controls.Add(detailPanel);

        var actions = new FlowLayoutPanel { Dock = DockStyle.Fill, AutoSize = true, FlowDirection = FlowDirection.LeftToRight };
        actions.Controls.AddRange([_exportButton, _undoButton, _checkedLabel]);

        var right = new TableLayoutPanel { Dock = DockStyle.Fill, ColumnCount = 1, RowCount = 5, Padding = new Padding(6) };
        right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        right.RowStyles.Add(new RowStyle(SizeType.Percent, 100));
        right.RowStyles.Add(new RowStyle(SizeType.AutoSize));
        right.Controls.Add(_header, 0, 0);
        right.Controls.Add(_warnings, 0, 1);
        right.Controls.Add(filterRow, 0, 2);
        right.Controls.Add(listSplit, 0, 3);
        right.Controls.Add(actions, 0, 4);

        var split = new SplitContainer { Dock = DockStyle.Fill, SplitterDistance = 420, FixedPanel = FixedPanel.Panel1 };
        split.Panel1.Controls.Add(left);
        split.Panel2.Controls.Add(right);

        Controls.Add(split);
        Controls.Add(tools);
        Controls.Add(statusStrip);
        _status.Text = "Ready.";
    }

    private void WireEvents()
    {
        _beforeButton.Click += async (_, _) => await TakeBeforeAsync();
        _afterButton.Click += async (_, _) => await TakeAfterAsync();
        _compareButton.Click += (_, _) => CompareSelected();
        _watchButton.CheckedChanged += async (_, _) => await SetWatchingAsync(_watchButton.Checked);
        _historyButton.Click += (_, _) => ShowHistory();
        _settingsButton.Click += (_, _) => ShowSettings();
        _adminButton.Click += (_, _) => RestartAsAdmin();

        _snapshots.SelectedIndexChanged += (_, _) => _compareButton.Enabled = !_busy && _snapshots.SelectedItems.Count == 2;
        _snapshots.DoubleClick += async (_, _) => await CompareWithNewestAsync();
        _snapshots.KeyDown += (_, e) =>
        {
            if (e.KeyCode == Keys.Delete)
            {
                DeleteSelected();
            }
            else if (e.KeyCode == Keys.F2)
            {
                RenameSelected();
            }
        };

        _filter.TextChanged += (_, _) => PopulateChanges();
        _hideReportOnly.CheckedChanged += (_, _) => PopulateChanges();
        _changes.ItemCheck += OnItemCheck;
        _changes.ItemChecked += (_, e) =>
        {
            if (_populating || e.Item.Tag is not Change change)
            {
                return;
            }

            if (e.Item.Checked)
            {
                _checked.Add(change);
            }
            else
            {
                _checked.Remove(change);
            }

            UpdateCheckedLabel();
        };
        _changes.SelectedIndexChanged += (_, _) => ShowDetails();
        _ignoreButton.Click += (_, _) => IgnoreSelected();
        _exportButton.Click += (_, _) => ExportReport();
        _undoButton.Click += async (_, _) => await ReviewUndoAsync();

        _watchTimer.Tick += async (_, _) => await WatchTickAsync();
        _tray.MouseClick += (_, _) => RestoreFromTray();
        _tray.BalloonTipClicked += (_, _) => RestoreFromTray();
        Resize += (_, _) =>
        {
            if (WindowState == FormWindowState.Minimized && _watchButton.Checked)
            {
                Hide(); // Keep watching from the tray.
            }
        };
        FormClosed += (_, _) =>
        {
            _watchTimer.Stop();
            _tray.Visible = false;
            _tray.Dispose();
        };
    }

    // ---------------------------------------------------------------- snapshots

    private async Task TakeBeforeAsync()
    {
        var label = PromptForm.Ask(this, "Before snapshot", "Name this snapshot (for example, the program you're about to install):",
            $"Before install {_app.Time(DateTimeOffset.Now)}");
        if (label is not null)
        {
            await TakeSnapshotAsync(label);
        }
    }

    private async Task TakeAfterAsync()
    {
        var previous = _app.Store.ListSnapshots().FirstOrDefault();
        if (previous is null)
        {
            MessageBox.Show(this, "There's no earlier snapshot to compare with yet. Take a \"before\" snapshot first, then install something.",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }

        var label = PromptForm.Ask(this, "After snapshot", $"Name this snapshot. It will be compared with \"{previous.Label}\":",
            $"After install {_app.Time(DateTimeOffset.Now)}");
        if (label is null)
        {
            return;
        }

        var after = await TakeSnapshotAsync(label);
        if (after is not null)
        {
            Compare(_app.Store.LoadSnapshot(previous.Id), after);
        }
    }

    private async Task<Snapshot?> TakeSnapshotAsync(string label)
    {
        if (_busy)
        {
            return null;
        }

        SetBusy(true, "Taking a snapshot…");
        try
        {
            var progress = new Progress<ItemCategory>(c => _status.Text = $"Reading {ItemCategoryNames.Plural(c).ToLowerInvariant()}…");
            var taker = _app.NewSnapshotTaker();
            var stopwatch = Stopwatch.StartNew();
            var snapshot = await Sta.Run(() => taker.Take(label, progress));
            await Task.Run(() => _app.Store.SaveSnapshot(snapshot));
            RefreshSnapshots(snapshot.Id);
            var problems = snapshot.Problems.Count > 0 ? $" {snapshot.Problems.Count} part(s) couldn't be read." : "";
            _status.Text = $"Snapshot \"{label}\" saved: {snapshot.Items.Count:N0} items in {stopwatch.Elapsed.TotalSeconds:0.0} s.{problems}";
            return snapshot;
        }
        catch (Exception ex)
        {
            _status.Text = "The snapshot didn't finish.";
            MessageBox.Show(this, $"The snapshot didn't finish: {ex.Message}", Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return null;
        }
        finally
        {
            SetBusy(false);
        }
    }

    private void RefreshSnapshots(string? select = null)
    {
        _snapshots.BeginUpdate();
        _snapshots.Items.Clear();
        foreach (var s in _app.Store.ListSnapshots())
        {
            var item = new ListViewItem([s.Label, _app.Time(s.TakenAt), s.ItemCount.ToString("N0"), s.WasElevated ? "Yes" : "No"]) { Tag = s };
            if (s.ProblemCount > 0)
            {
                item.ToolTipText = $"{s.ProblemCount} part(s) couldn't be read when this was taken.";
            }

            _snapshots.Items.Add(item);
            if (s.Id == select)
            {
                item.Selected = true;
            }
        }

        _snapshots.EndUpdate();
        _afterButton.Enabled = !_busy && _snapshots.Items.Count > 0;
    }

    private IEnumerable<SnapshotSummary> SelectedSnapshots() =>
        _snapshots.SelectedItems.Cast<ListViewItem>().Select(i => (SnapshotSummary)i.Tag!);

    private void CompareSelected()
    {
        var picked = SelectedSnapshots().OrderBy(s => s.TakenAt).ToList();
        if (picked.Count == 2)
        {
            Compare(_app.Store.LoadSnapshot(picked[0].Id), _app.Store.LoadSnapshot(picked[1].Id));
        }
    }

    private Task CompareWithNewestAsync()
    {
        var picked = SelectedSnapshots().FirstOrDefault();
        var newest = _app.Store.ListSnapshots().FirstOrDefault();
        if (picked is null || newest is null)
        {
            return Task.CompletedTask;
        }

        if (picked.Id == newest.Id)
        {
            MessageBox.Show(this, "This is the newest snapshot. Pick an older one, or select two snapshots and choose \"Compare selected\".",
                Text, MessageBoxButtons.OK, MessageBoxIcon.Information);
            return Task.CompletedTask;
        }

        Compare(_app.Store.LoadSnapshot(picked.Id), _app.Store.LoadSnapshot(newest.Id));
        return Task.CompletedTask;
    }

    private void RenameSelected()
    {
        var picked = SelectedSnapshots().FirstOrDefault();
        if (picked is null)
        {
            return;
        }

        var label = PromptForm.Ask(this, "Rename snapshot", "New name:", picked.Label);
        if (label is not null)
        {
            _app.Store.RenameSnapshot(picked.Id, label);
            RefreshSnapshots(picked.Id);
        }
    }

    private void DeleteSelected()
    {
        var picked = SelectedSnapshots().ToList();
        if (picked.Count == 0)
        {
            return;
        }

        var what = picked.Count == 1 ? $"the snapshot \"{picked[0].Label}\"" : $"these {picked.Count} snapshots";
        if (MessageBox.Show(this, $"Delete {what}? This only removes the app's saved record, nothing on your PC.", Text,
                MessageBoxButtons.YesNo, MessageBoxIcon.Question, MessageBoxDefaultButton.Button2) != DialogResult.Yes)
        {
            return;
        }

        foreach (var s in picked)
        {
            _app.Store.DeleteSnapshot(s.Id);
            if (s.Id == _baselineId)
            {
                _baselineId = null;
            }
        }

        RefreshSnapshots();
    }

    // ---------------------------------------------------------------- comparison

    private void Compare(Snapshot before, Snapshot after)
    {
        _before = before;
        _after = after;
        _diff = SnapshotDiffer.Compare(before, after, _app.Settings.IgnoreRules);
        _proposals.Clear();
        _checked.Clear();
        foreach (var change in _diff.Changes)
        {
            _proposals[change] = UndoPlanner.Propose(change, _app.UndoOptions);
        }

        _header.Text = $"\"{before.Label}\" ({_app.Time(before.TakenAt)})  →  \"{after.Label}\" ({_app.Time(after.TakenAt)}):  {DiffReport.Summary(_diff)}";
        var notes = _diff.Warnings.ToList();
        if (_diff.NotCompared.Count > 0)
        {
            notes.Add("Not compared, because only one snapshot has them: " + string.Join(", ", _diff.NotCompared.Select(ItemCategoryNames.Plural)) + ".");
        }

        _warnings.Text = string.Join(Environment.NewLine, notes);
        _warnings.Visible = notes.Count > 0;
        _exportButton.Enabled = true;
        PopulateChanges();
        if (_diff.Changes.Count == 0)
        {
            _details.Text = "No changes were found between these two snapshots.";
        }
    }

    private void ShowEmpty()
    {
        _header.Text = "No comparison open";
        _details.Text = EmptyHint;
        UpdateCheckedLabel();
    }

    private void PopulateChanges()
    {
        if (_diff is null)
        {
            return;
        }

        var filter = _filter.Text.Trim();
        _populating = true;
        _changes.BeginUpdate();
        _changes.Items.Clear();
        _changes.Groups.Clear();
        foreach (var group in _diff.ByCategory())
        {
            var shown = group.Where(c => Matches(c, filter) && (!_hideReportOnly.Checked || _proposals[c].CanUndo)).ToList();
            if (shown.Count == 0)
            {
                continue;
            }

            var lvGroup = new ListViewGroup($"{ItemCategoryNames.Plural(group.Key)} ({shown.Count})") { CollapsedState = ListViewGroupCollapsedState.Expanded };
            _changes.Groups.Add(lvGroup);
            foreach (var change in shown)
            {
                var proposal = _proposals[change];
                var item = new ListViewItem(
                    [ChangeText.Kind(change.Kind), change.DisplayName, UndoLabel(proposal), proposal.NeedsAdmin ? "Yes" : "", ChangeText.DetailsLine(change)], lvGroup)
                {
                    Tag = change,
                    Checked = _checked.Contains(change),
                    ToolTipText = proposal.Explanation,
                    ForeColor = proposal.CanUndo ? SystemColors.WindowText : SystemColors.GrayText,
                };
                item.UseItemStyleForSubItems = false;
                item.SubItems[0].ForeColor = change.Kind switch
                {
                    ChangeKind.Added => Color.FromArgb(26, 127, 55),
                    ChangeKind.Removed => Color.FromArgb(207, 34, 46),
                    _ => Color.FromArgb(154, 103, 0),
                };
                for (var i = 1; i < item.SubItems.Count; i++)
                {
                    item.SubItems[i].ForeColor = item.ForeColor;
                }

                _changes.Items.Add(item);
            }
        }

        _changes.EndUpdate();
        _populating = false;
        UpdateCheckedLabel();
        ShowDetails();
    }

    private static bool Matches(Change change, string filter) =>
        filter.Length == 0
        || change.DisplayName.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
        || change.Key.Contains(filter, StringComparison.CurrentCultureIgnoreCase)
        || ChangeText.DetailsLine(change).Contains(filter, StringComparison.CurrentCultureIgnoreCase);

    private static string UndoLabel(UndoProposal p) => p.Availability switch
    {
        UndoAvailability.Available => "Can undo",
        UndoAvailability.NothingToDo => "Nothing to undo",
        _ => "Report only",
    };

    private void OnItemCheck(object? sender, ItemCheckEventArgs e)
    {
        if (_populating)
        {
            return;
        }

        if (_changes.Items[e.Index].Tag is Change change && !_proposals[change].CanUndo && e.NewValue == CheckState.Checked)
        {
            e.NewValue = CheckState.Unchecked; // Only changes the app can safely reverse can be ticked.
            _status.Text = _proposals[change].Explanation;
        }
    }

    private void UpdateCheckedLabel()
    {
        var count = _checked.Count;
        _undoButton.Enabled = !_busy && count > 0;
        _undoButton.Text = count > 0 ? $"Review undo for {count} change{(count == 1 ? "" : "s")}…" : "Review undo…";
        _checkedLabel.Text = _diff is null
            ? ""
            : count == 0 ? "Tick the changes you want to reverse. Nothing is changed until you review and confirm." : "";
    }

    private Change? SelectedChange => _changes.SelectedItems.Count == 1 ? _changes.SelectedItems[0].Tag as Change : null;

    private void ShowDetails()
    {
        var change = SelectedChange;
        _ignoreButton.Enabled = change is not null;
        _toolButton.Visible = false;
        if (change is null)
        {
            if (_diff is not null && _diff.Changes.Count > 0)
            {
                _details.Text = "Select a change to see its details and what undoing it would do.";
            }

            return;
        }

        var proposal = _proposals[change];
        var lines = new List<string>
        {
            $"{ChangeText.Kind(change.Kind)}: {change.DisplayName}",
            $"Kind: {ItemCategoryNames.Plural(change.Category)}",
            $"Identifier: {change.Key}",
            "",
        };
        lines.AddRange(ChangeText.Details(change).Select(d => $"{d.Name}: {d.Value}"));
        lines.Add("");
        lines.Add($"Undo: {UndoLabel(proposal)}. {proposal.Explanation}");
        foreach (var step in proposal.Steps)
        {
            lines.Add($"  • {step.Description}{(step.NeedsAdmin ? " (needs administrator)" : "")}");
            if (step.Value is not null)
            {
                lines.Add($"    {step.Value}");
            }
        }

        _details.Text = string.Join(Environment.NewLine, lines);

        if (AppServices.WindowsToolFor(change.Category, change.Current) is { } tool)
        {
            _toolButton.Text = tool.Label;
            _toolButton.Visible = true;
            _toolButton.Click -= OnToolClick;
            _toolButton.Click += OnToolClick;
            _toolButton.Tag = tool.Open;
        }
    }

    private void OnToolClick(object? sender, EventArgs e) => (_toolButton.Tag as Action)?.Invoke();

    private void IgnoreSelected()
    {
        var change = SelectedChange;
        if (change is null || _before is null || _after is null)
        {
            return;
        }

        var pattern = PromptForm.Ask(this, "Hide changes like this",
            $"Hide {ItemCategoryNames.Plural(change.Category).ToLowerInvariant()} whose name or identifier matches this pattern (* matches anything). You can remove it in Settings.",
            change.Key);
        if (pattern is null)
        {
            return;
        }

        _app.Settings.IgnoreRules.Add(new IgnoreRule(change.Category, pattern));
        _app.SaveSettings();
        Compare(_before, _after);
    }

    private void ExportReport()
    {
        if (_diff is null)
        {
            return;
        }

        using var dialog = new SaveFileDialog
        {
            Title = "Export report",
            Filter = "Web page (*.html)|*.html|Markdown (*.md)|*.md",
            FileName = $"Install changes {DateTimeOffset.Now:yyyy-MM-dd HHmm}",
            AddExtension = true,
        };
        if (dialog.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        var markdown = dialog.FilterIndex == 2 || dialog.FileName.EndsWith(".md", StringComparison.OrdinalIgnoreCase);
        var text = markdown ? DiffReport.ToMarkdown(_diff, _app.Zone, _app.UndoOptions) : DiffReport.ToHtml(_diff, _app.Zone, _app.UndoOptions);
        File.WriteAllText(dialog.FileName, text);
        _status.Text = $"Report saved to {dialog.FileName}.";
        if (!markdown && MessageBox.Show(this, "Report saved. Open it now?", Text, MessageBoxButtons.YesNo, MessageBoxIcon.Information) == DialogResult.Yes)
        {
            AppServices.Open(dialog.FileName);
        }
    }

    // ---------------------------------------------------------------- undo

    private async Task ReviewUndoAsync()
    {
        var chosen = _checked.Select(c => _proposals[c]).Where(p => p.CanUndo).ToList();
        if (chosen.Count == 0)
        {
            return;
        }

        using var review = new UndoReviewForm(_app, chosen);
        if (review.ShowDialog(this) != DialogResult.OK)
        {
            return;
        }

        var steps = UndoPlanner.Steps(chosen);
        var journal = await RunUndoAsync(runner => runner.Apply(steps, new UndoRunOptions
        {
            BackupFolder = _app.Store.NewBackupFolder(DateTimeOffset.Now),
            CreateRestorePoint = review.CreateRestorePoint,
        }));
        if (journal is null)
        {
            return;
        }

        if (journal.Status == RunStatus.NoRestorePoint)
        {
            var answer = MessageBox.Show(this,
                journal.Message + "\n\nGo ahead with only the registry backup? Nothing has been changed yet.",
                Text, MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2);
            if (answer != DialogResult.Yes)
            {
                return;
            }

            journal = await RunUndoAsync(runner => runner.Apply(steps, new UndoRunOptions
            {
                BackupFolder = _app.Store.NewBackupFolder(DateTimeOffset.Now),
                CreateRestorePoint = false,
            }));
            if (journal is null)
            {
                return;
            }
        }

        if (journal.Status == RunStatus.Finished)
        {
            _app.Store.SaveJournal(journal);
            _checked.Clear();
            PopulateChanges();
        }

        UndoResultForm.Show(this, _app, journal);
    }

    internal async Task<UndoJournal?> RunUndoAsync(Func<UndoRunner, UndoJournal> run)
    {
        SetBusy(true, "Making the changes…");
        try
        {
            var runner = _app.NewUndoRunner();
            return await Sta.Run(() => run(runner));
        }
        catch (Exception ex)
        {
            MessageBox.Show(this, $"Something went wrong: {ex.Message}", Text, MessageBoxButtons.OK, MessageBoxIcon.Error);
            return null;
        }
        finally
        {
            SetBusy(false);
            _status.Text = "Ready.";
        }
    }

    private void ShowHistory()
    {
        using var history = new HistoryForm(_app, this);
        history.ShowDialog(this);
    }

    private void ShowSettings()
    {
        using var settings = new SettingsForm(_app);
        if (settings.ShowDialog(this) == DialogResult.OK && _before is not null && _after is not null)
        {
            Compare(_before, _after);
        }
    }

    // ---------------------------------------------------------------- admin

    private void UpdateAdminState()
    {
        var admin = _app.IsElevated;
        _adminButton.Visible = !admin;
        _adminLabel.Text = admin ? "Running as administrator" : "Not running as administrator";
        _adminLabel.ToolTipText = admin
            ? "Everything can be read, and system-wide changes can be undone."
            : "Some items can't be read without administrator rights, and undoing system-wide changes needs them.";
    }

    private void RestartAsAdmin()
    {
        if (_busy)
        {
            return;
        }

        if (AppServices.RestartAsAdmin())
        {
            Close();
        }
    }

    // ---------------------------------------------------------------- watch mode

    private async Task SetWatchingAsync(bool on)
    {
        if (!on)
        {
            _watchTimer.Stop();
            _watcher = null;
            _tray.Visible = false;
            _status.Text = "Stopped watching for installers.";
            return;
        }

        _watcher = new InstallerWatcher(TimeProvider.System, TimeSpan.FromSeconds(20), _app.Settings.ExtraInstallerNames, Environment.ProcessId);
        _tray.Visible = true;
        var newest = _app.Store.ListSnapshots().FirstOrDefault();
        if (newest is not null && DateTimeOffset.Now - newest.TakenAt < TimeSpan.FromMinutes(10))
        {
            _baselineId = newest.Id;
        }
        else
        {
            var baseline = await TakeSnapshotAsync($"Watch starting point {_app.Time(DateTimeOffset.Now)}");
            if (baseline is null)
            {
                _watchButton.Checked = false;
                return;
            }

            _baselineId = baseline.Id;
        }

        _watchTimer.Start();
        _status.Text = "Watching for installers. Minimise the window to keep watching from the tray.";
        _tray.ShowBalloonTip(4000, "Watching for installers", "Run an installer. When it finishes, I'll show what it changed.", ToolTipIcon.Info);
    }

    private async Task WatchTickAsync()
    {
        if (_watcher is null)
        {
            return;
        }

        var processes = new List<ProcessInfo>();
        foreach (var p in Process.GetProcesses())
        {
            using (p)
            {
                try
                {
                    processes.Add(new ProcessInfo(p.Id, p.ProcessName, p.SessionId));
                }
                catch (InvalidOperationException)
                {
                    // It exited while we looked.
                }
            }
        }

        var e = _watcher.Observe(processes);
        if (e?.Kind == WatchEventKind.InstallerStarted)
        {
            _status.Text = $"Installer running: {string.Join(", ", e.InstallerNames)}. Waiting for it to finish…";
            _tray.ShowBalloonTip(3000, "Installer detected", $"{string.Join(", ", e.InstallerNames)} is running. I'll compare when it finishes.", ToolTipIcon.Info);
        }
        else if (e?.Kind == WatchEventKind.InstallFinished)
        {
            _pendingFinish = e;
        }

        if (_pendingFinish is not null && !_busy)
        {
            var finished = _pendingFinish;
            _pendingFinish = null;
            await OnInstallFinishedAsync(finished);
        }
    }

    private async Task OnInstallFinishedAsync(WatchEvent e)
    {
        var names = string.Join(", ", e.InstallerNames);
        var after = await TakeSnapshotAsync($"After {names} {_app.Time(DateTimeOffset.Now)}");
        if (after is null)
        {
            return;
        }

        if (_baselineId is not null && _app.Store.ListSnapshots().Any(s => s.Id == _baselineId))
        {
            Compare(_app.Store.LoadSnapshot(_baselineId), after);
            var count = _diff?.Changes.Count ?? 0;
            _tray.ShowBalloonTip(6000, "Install finished",
                $"{names} finished. {count} change{(count == 1 ? "" : "s")} found. Click to review.", ToolTipIcon.Info);
        }

        _baselineId = after.Id; // The next install is compared with the PC as it is now.
    }

    private void RestoreFromTray()
    {
        Show();
        if (WindowState == FormWindowState.Minimized)
        {
            WindowState = FormWindowState.Normal;
        }

        Activate();
    }

    // ---------------------------------------------------------------- busy state

    private void SetBusy(bool busy, string? message = null)
    {
        _busy = busy;
        _progress.Visible = busy;
        _beforeButton.Enabled = !busy;
        _afterButton.Enabled = !busy && _snapshots.Items.Count > 0;
        _compareButton.Enabled = !busy && _snapshots.SelectedItems.Count == 2;
        _historyButton.Enabled = _settingsButton.Enabled = _adminButton.Enabled = !busy;
        _undoButton.Enabled = !busy && _checked.Count > 0;
        UseWaitCursor = busy;
        if (message is not null)
        {
            _status.Text = message;
        }
    }
}

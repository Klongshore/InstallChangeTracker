using InstallChangeTracker.Core.Undo;

namespace InstallChangeTracker.App.Ui;

/// <summary>Says what an undo (or revert) run did, step by step.</summary>
internal static class UndoResultForm
{
    public static void Show(IWin32Window owner, AppServices app, UndoJournal journal)
    {
        var lines = new List<string> { journal.Message };
        if (journal.RestorePointMessage is { } rp)
        {
            lines.Add(journal.RestorePointCreated ? "A System Restore point was made first." : "No restore point: " + rp);
        }

        if (journal.Entries.Count > 0)
        {
            lines.Add("");
            foreach (var e in journal.Entries)
            {
                var mark = e.Outcome switch
                {
                    StepOutcome.Done => "Done",
                    StepOutcome.AlreadyDone => "Already as wanted",
                    _ => "Failed",
                };
                lines.Add($"{mark}: {e.Step.Description}{(e.Error is null ? "" : $" ({e.Error})")}");
            }
        }

        if (journal.Entries.Any(e => e.Outcome == StepOutcome.Done))
        {
            lines.Add("");
            lines.Add("You can put these back from Undo history. Shell extension changes take effect after Explorer restarts or you sign out.");
        }

        if (journal.BackupFolder is not null && journal.BackupFiles.Count > 0)
        {
            lines.Add($"Backups: {journal.BackupFolder}");
        }

        var icon = journal.Status != RunStatus.Finished || journal.FailedCount > 0 ? MessageBoxIcon.Warning : MessageBoxIcon.Information;
        MessageBox.Show(owner, string.Join(Environment.NewLine, lines), "Install Change Tracker", MessageBoxButtons.OK, icon);
    }
}

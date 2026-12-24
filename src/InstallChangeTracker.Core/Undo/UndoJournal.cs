namespace InstallChangeTracker.Core.Undo;

public enum StepOutcome
{
    /// <summary>The change was made. <see cref="JournalEntry.Inverse"/> puts it back.</summary>
    Done,
    /// <summary>The system was already in the wanted state, so nothing was touched.</summary>
    AlreadyDone,
    Failed,
}

public sealed record JournalEntry(UndoStep Step, StepOutcome Outcome, UndoStep? Inverse, string? Error = null);

public enum RunStatus
{
    /// <summary>Every step ran (some may have failed individually).</summary>
    Finished,
    /// <summary>Nothing was changed because a step needs administrator rights.</summary>
    NeedsAdmin,
    /// <summary>Nothing was changed because a restore point couldn't be made and the user didn't allow going on without one.</summary>
    NoRestorePoint,
    /// <summary>Nothing was changed because the backup couldn't be written.</summary>
    BackupFailed,
}

/// <summary>A record of one undo run: what was done, and how to put it back.</summary>
public sealed class UndoJournal
{
    public required string Id { get; init; }
    public required DateTimeOffset RanAt { get; init; }
    public required RunStatus Status { get; init; }
    public string Message { get; init; } = "";
    public string? RestorePointMessage { get; init; }
    public bool RestorePointCreated { get; init; }
    public string? BackupFolder { get; init; }
    public List<string> BackupFiles { get; init; } = [];
    public List<JournalEntry> Entries { get; init; } = [];

    /// <summary>Set when this run was itself reverted, so it isn't reverted twice.</summary>
    public DateTimeOffset? RevertedAt { get; set; }

    /// <summary>The id of the run this one reverted, if it was a revert.</summary>
    public string? RevertOf { get; init; }

    public int DoneCount => Entries.Count(e => e.Outcome == StepOutcome.Done);
    public int FailedCount => Entries.Count(e => e.Outcome == StepOutcome.Failed);
    public bool CanRevert => RevertedAt is null && RevertOf is null && Entries.Any(e => e.Outcome == StepOutcome.Done && e.Inverse is not null);
}

using InstallChangeTracker.Core.Diffing;
using InstallChangeTracker.Core.Model;

namespace InstallChangeTracker.Core.Undo;

public enum UndoAvailability
{
    /// <summary>The app can reverse this change with the listed steps.</summary>
    Available,
    /// <summary>The change is already reversed or harmless as it stands.</summary>
    NothingToDo,
    /// <summary>The app only reports this change; <see cref="UndoProposal.Explanation"/> says what the user can do.</summary>
    ReportOnly,
}

/// <summary>What undoing one change would do, in plain words, before anything is touched.</summary>
public sealed class UndoProposal
{
    public required Change Change { get; init; }
    public required UndoAvailability Availability { get; init; }
    public required string Explanation { get; init; }
    public IReadOnlyList<UndoStep> Steps { get; init; } = [];

    public bool NeedsAdmin => Steps.Any(s => s.NeedsAdmin);
    public bool CanUndo => Availability == UndoAvailability.Available;
}

public sealed record UndoOptions
{
    /// <summary>What a service an installer added should be set to: Manual (starts only when asked) or Disabled.</summary>
    public ServiceStartType NewServiceStartType { get; init; } = ServiceStartType.Manual;
}

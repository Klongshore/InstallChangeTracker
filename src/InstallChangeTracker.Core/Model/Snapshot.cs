namespace InstallChangeTracker.Core.Model;

public sealed class Snapshot
{
    public required string Id { get; init; }
    public required string Label { get; set; }
    public required DateTimeOffset TakenAt { get; init; }
    public string MachineName { get; init; } = "";
    public string UserName { get; init; } = "";
    public bool WasElevated { get; init; }
    public int FormatVersion { get; init; } = 1;

    /// <summary>Categories that were collected (fully or partly). A category missing here wasn't collected.</summary>
    public List<ItemCategory> Categories { get; init; } = [];
    public List<SnapshotItem> Items { get; init; } = [];
    public List<CollectorProblem> Problems { get; init; } = [];
}

/// <summary>Something a collector couldn't read, such as a key that needs administrator rights.</summary>
public sealed record CollectorProblem(ItemCategory Category, string Message, bool NeedsAdmin = false);

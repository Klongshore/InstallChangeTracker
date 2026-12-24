using InstallChangeTracker.Core.Model;

namespace InstallChangeTracker.Core.Diffing;

public enum ChangeKind { Added, Modified, Removed }

public sealed record PropertyChange(string Name, string? Before, string? After);

/// <summary>One thing that differs between two snapshots.</summary>
public sealed class Change
{
    public required ItemCategory Category { get; init; }
    public required string Key { get; init; }
    public required string DisplayName { get; init; }
    public required ChangeKind Kind { get; init; }
    public SnapshotItem? Before { get; init; }
    public SnapshotItem? After { get; init; }
    public IReadOnlyList<PropertyChange> PropertyChanges { get; init; } = [];

    /// <summary>The item as it is now, or as it was if it was removed.</summary>
    public SnapshotItem Current => After ?? Before!;

    public string Summary => Kind switch
    {
        ChangeKind.Added => "Added",
        ChangeKind.Removed => "Removed",
        _ => string.Join("; ", PropertyChanges.Select(p => $"{p.Name}: {Show(p.Before)} → {Show(p.After)}")),
    };

    private static string Show(string? value) => value is null ? "(none)" : value.Length == 0 ? "(empty)" : value;
}

public sealed record SnapshotHeader(string Id, string Label, DateTimeOffset TakenAt, bool WasElevated)
{
    public static SnapshotHeader From(Snapshot s) => new(s.Id, s.Label, s.TakenAt, s.WasElevated);
}

public sealed class SnapshotDiff
{
    public required SnapshotHeader Before { get; init; }
    public required SnapshotHeader After { get; init; }
    public required IReadOnlyList<Change> Changes { get; init; }

    /// <summary>Categories only one of the snapshots recorded, so they weren't compared.</summary>
    public IReadOnlyList<ItemCategory> NotCompared { get; init; } = [];

    /// <summary>Plain-English cautions about how far to trust this comparison.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    /// <summary>How many changes matched an ignore rule and were left out.</summary>
    public int IgnoredCount { get; init; }

    public IEnumerable<IGrouping<ItemCategory, Change>> ByCategory() => Changes.GroupBy(c => c.Category);
}

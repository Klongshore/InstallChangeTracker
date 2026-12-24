using InstallChangeTracker.Core.Model;

namespace InstallChangeTracker.Core.Tests;

/// <summary>Small builders that keep the tests readable.</summary>
internal static class Build
{
    public static readonly DateTimeOffset Morning = new(2026, 12, 14, 9, 0, 0, TimeSpan.FromHours(-5));

    public static SnapshotItem Item(ItemCategory category, string key, params (string Name, string Value)[] props)
    {
        var item = new SnapshotItem { Category = category, Key = key, DisplayName = key };
        foreach (var (name, value) in props)
        {
            item.Properties[name] = value;
        }

        return item;
    }

    public static Snapshot Snapshot(string label, params SnapshotItem[] items) => Snapshot(label, Morning, items);

    public static Snapshot Snapshot(string label, DateTimeOffset takenAt, params SnapshotItem[] items) => new()
    {
        Id = label,
        Label = label,
        TakenAt = takenAt,
        Categories = Enum.GetValues<ItemCategory>().ToList(),
        Items = items.ToList(),
    };
}

using InstallChangeTracker.Core.Model;

namespace InstallChangeTracker.Core.Diffing;

/// <summary>Compares two snapshots and lists what was added, removed or changed.</summary>
public static class SnapshotDiffer
{
    public static SnapshotDiff Compare(Snapshot before, Snapshot after, IEnumerable<IgnoreRule>? ignoreRules = null)
    {
        var rules = ignoreRules?.ToList() ?? [];
        var compared = before.Categories.Intersect(after.Categories).ToHashSet();
        var notCompared = before.Categories.Union(after.Categories).Where(c => !compared.Contains(c)).Order().ToList();

        var changes = new List<Change>();
        var ignored = 0;
        foreach (var category in compared)
        {
            var old = Index(before, category);
            var now = Index(after, category);

            foreach (var (key, item) in now)
            {
                Change? change = old.TryGetValue(key, out var was)
                    ? Modified(was, item)
                    : new Change { Category = category, Key = item.Key, DisplayName = item.DisplayName, Kind = ChangeKind.Added, After = item };
                Keep(change);
            }

            foreach (var (key, item) in old)
            {
                if (!now.ContainsKey(key))
                {
                    Keep(new Change { Category = category, Key = item.Key, DisplayName = item.DisplayName, Kind = ChangeKind.Removed, Before = item });
                }
            }
        }

        return new SnapshotDiff
        {
            Before = SnapshotHeader.From(before),
            After = SnapshotHeader.From(after),
            Changes = changes
                .OrderBy(c => c.Category)
                .ThenBy(c => c.Kind)
                .ThenBy(c => c.DisplayName, StringComparer.CurrentCultureIgnoreCase)
                .ThenBy(c => c.Key, StringComparer.OrdinalIgnoreCase)
                .ToList(),
            NotCompared = notCompared,
            Warnings = Warnings(before, after, compared),
            IgnoredCount = ignored,
        };

        void Keep(Change? change)
        {
            if (change is null)
            {
                return;
            }

            if (rules.Any(r => r.Matches(change.Category, change.Key, change.DisplayName)))
            {
                ignored++;
            }
            else
            {
                changes.Add(change);
            }
        }
    }

    private static Dictionary<string, SnapshotItem> Index(Snapshot snapshot, ItemCategory category)
    {
        var index = new Dictionary<string, SnapshotItem>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in snapshot.Items.Where(i => i.Category == category))
        {
            index.TryAdd(item.Key, item);
        }

        return index;
    }

    private static Change? Modified(SnapshotItem before, SnapshotItem after)
    {
        var props = new List<PropertyChange>();
        if (!string.Equals(before.DisplayName, after.DisplayName, StringComparison.OrdinalIgnoreCase))
        {
            props.Add(new PropertyChange("Name", before.DisplayName, after.DisplayName));
        }

        var names = before.Properties.Keys.Union(after.Properties.Keys, StringComparer.OrdinalIgnoreCase)
            .Order(StringComparer.OrdinalIgnoreCase);
        foreach (var name in names)
        {
            var a = before.Get(name);
            var b = after.Get(name);
            if (!string.Equals(a, b, StringComparison.Ordinal))
            {
                props.Add(new PropertyChange(name, a, b));
            }
        }

        return props.Count == 0
            ? null
            : new Change
            {
                Category = after.Category,
                Key = after.Key,
                DisplayName = after.DisplayName,
                Kind = ChangeKind.Modified,
                Before = before,
                After = after,
                PropertyChanges = props,
            };
    }

    private static List<string> Warnings(Snapshot before, Snapshot after, HashSet<ItemCategory> compared)
    {
        var warnings = new List<string>();
        if (before.WasElevated != after.WasElevated)
        {
            var (admin, plain) = before.WasElevated ? ("before", "after") : ("after", "before");
            warnings.Add($"The {admin} snapshot was taken as administrator and the {plain} one wasn't, so some items may look " +
                         $"{(before.WasElevated ? "removed" : "added")} only because they couldn't be read. Take both the same way for a clean comparison.");
        }

        foreach (var category in compared.Order())
        {
            var hadProblems = before.Problems.Any(p => p.Category == category) || after.Problems.Any(p => p.Category == category);
            if (hadProblems)
            {
                warnings.Add($"Some {ItemCategoryNames.Plural(category).ToLowerInvariant()} couldn't be read in one of the snapshots, so changes there may be incomplete.");
            }
        }

        if (after.TakenAt < before.TakenAt)
        {
            warnings.Add("The \"after\" snapshot is older than the \"before\" one, so additions and removals are reversed.");
        }

        return warnings;
    }
}

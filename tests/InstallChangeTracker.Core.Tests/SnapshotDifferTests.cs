using InstallChangeTracker.Core.Diffing;
using InstallChangeTracker.Core.Model;
using static InstallChangeTracker.Core.Tests.Build;

namespace InstallChangeTracker.Core.Tests;

[TestClass]
public sealed class SnapshotDifferTests
{
    private static readonly DateTimeOffset Later = Morning.AddMinutes(10);

    [TestMethod]
    public void ServiceOnlyInAfter_Compared_IsAdded()
    {
        var before = Snapshot("before");
        var after = Snapshot("after", Later, Item(ItemCategory.Service, "FooUpdater"));

        var diff = SnapshotDiffer.Compare(before, after);

        Assert.AreEqual(ChangeKind.Added, diff.Changes.Single().Kind);
    }

    [TestMethod]
    public void RunValueOnlyInBefore_Compared_IsRemoved()
    {
        var before = Snapshot("before", Item(ItemCategory.StartupEntry, @"HKCU\Run|Foo"));
        var after = Snapshot("after", Later);

        var diff = SnapshotDiffer.Compare(before, after);

        Assert.AreEqual(ChangeKind.Removed, diff.Changes.Single().Kind);
    }

    [TestMethod]
    public void ServiceStartTypeChanged_Compared_ListsOldAndNewStartType()
    {
        var before = Snapshot("before", Item(ItemCategory.Service, "Foo", (Props.StartType, "Manual")));
        var after = Snapshot("after", Later, Item(ItemCategory.Service, "Foo", (Props.StartType, "Automatic")));

        var diff = SnapshotDiffer.Compare(before, after);

        Assert.AreEqual(new PropertyChange(Props.StartType, "Manual", "Automatic"), diff.Changes.Single().PropertyChanges.Single());
    }

    [TestMethod]
    public void IdenticalItems_Compared_NoChanges()
    {
        var before = Snapshot("before", Item(ItemCategory.Service, "Foo", (Props.StartType, "Manual")));
        var after = Snapshot("after", Later, Item(ItemCategory.Service, "Foo", (Props.StartType, "Manual")));

        var diff = SnapshotDiffer.Compare(before, after);

        Assert.AreEqual(0, diff.Changes.Count);
    }

    [TestMethod]
    public void KeysDifferOnlyInCase_Compared_TreatedAsSameItem()
    {
        var before = Snapshot("before", Item(ItemCategory.FileSystem, @"%ProgramFiles%\Foo"));
        var after = Snapshot("after", Later, Item(ItemCategory.FileSystem, @"%PROGRAMFILES%\foo"));

        var diff = SnapshotDiffer.Compare(before, after);

        Assert.AreEqual(0, diff.Changes.Count);
    }

    [TestMethod]
    public void SameKeyInDifferentCategories_Compared_NotConfused()
    {
        var before = Snapshot("before", Item(ItemCategory.Service, "Foo"));
        var after = Snapshot("after", Later, Item(ItemCategory.Driver, "Foo"));

        var diff = SnapshotDiffer.Compare(before, after);

        CollectionAssert.AreEquivalent(
            new[] { (ItemCategory.Service, ChangeKind.Removed), (ItemCategory.Driver, ChangeKind.Added) },
            diff.Changes.Select(c => (c.Category, c.Kind)).ToArray());
    }

    [TestMethod]
    public void CategoryCollectedOnlyAfter_Compared_IsNotComparedAndNotReportedAsAdded()
    {
        var before = Snapshot("before");
        before.Categories.Remove(ItemCategory.BrowserExtension);
        var after = Snapshot("after", Later, Item(ItemCategory.BrowserExtension, "Chrome|Default|abc"));

        var diff = SnapshotDiffer.Compare(before, after);

        Assert.AreEqual(0, diff.Changes.Count);
        CollectionAssert.AreEqual(new[] { ItemCategory.BrowserExtension }, diff.NotCompared.ToArray());
    }

    [TestMethod]
    public void ChangesInSeveralCategories_Compared_SortedByCategoryThenKindThenName()
    {
        var before = Snapshot("before", Item(ItemCategory.Service, "Zed"), Item(ItemCategory.Service, "Old"));
        var after = Snapshot("after", Later,
            Item(ItemCategory.FileSystem, "b"),
            Item(ItemCategory.Service, "Zed"),
            Item(ItemCategory.Service, "Beta"),
            Item(ItemCategory.Service, "alpha"),
            Item(ItemCategory.InstalledProgram, "App"));

        var diff = SnapshotDiffer.Compare(before, after);

        CollectionAssert.AreEqual(new[] { "App", "alpha", "Beta", "Old", "b" }, diff.Changes.Select(c => c.DisplayName).ToArray());
    }

    [TestMethod]
    public void ChangeMatchingIgnoreRule_Compared_LeftOutAndCounted()
    {
        var before = Snapshot("before");
        var after = Snapshot("after", Later,
            Item(ItemCategory.ScheduledTask, @"\Microsoft\Windows\Defender\Scan"),
            Item(ItemCategory.ScheduledTask, @"\FooUpdate"));
        var rules = new[] { new IgnoreRule(ItemCategory.ScheduledTask, @"\microsoft\*") };

        var diff = SnapshotDiffer.Compare(before, after, rules);

        Assert.AreEqual(@"\FooUpdate", diff.Changes.Single().Key);
        Assert.AreEqual(1, diff.IgnoredCount);
    }

    [TestMethod]
    public void IgnoreRuleForOtherCategory_Compared_ChangeKept()
    {
        var before = Snapshot("before");
        var after = Snapshot("after", Later, Item(ItemCategory.Service, "FooUpdater"));
        var rules = new[] { new IgnoreRule(ItemCategory.Driver, "Foo*") };

        var diff = SnapshotDiffer.Compare(before, after, rules);

        Assert.AreEqual(1, diff.Changes.Count);
    }

    [TestMethod]
    public void OnlyBeforeTakenAsAdmin_Compared_WarnsAboutMisleadingRemovals()
    {
        var before = new Snapshot { Id = "b", Label = "b", TakenAt = Morning, WasElevated = true, Categories = [ItemCategory.Service] };
        var after = new Snapshot { Id = "a", Label = "a", TakenAt = Later, WasElevated = false, Categories = [ItemCategory.Service] };

        var diff = SnapshotDiffer.Compare(before, after);

        StringAssert.Contains(diff.Warnings.Single(), "removed");
    }

    [TestMethod]
    public void CollectorProblemInAfter_Compared_WarnsThatCategoryMayBeIncomplete()
    {
        var before = Snapshot("before");
        var after = Snapshot("after", Later);
        after.Problems.Add(new CollectorProblem(ItemCategory.ScheduledTask, "Access denied", NeedsAdmin: true));

        var diff = SnapshotDiffer.Compare(before, after);

        StringAssert.Contains(diff.Warnings.Single(), "scheduled tasks");
    }

    [TestMethod]
    [DataRow("*Foo*", "C:\\Program Files\\FOO Corp", true)]
    [DataRow("C:\\Program Files\\*", "C:\\Program Files\\Bar", true)]
    [DataRow("Foo", "Foobar", false)]
    [DataRow("a*b*c", "aXXbYYc", true)]
    [DataRow("a*b*c", "aXXbYY", false)]
    public void Pattern_Matched_FollowsWildcardRules(string pattern, string text, bool expected)
    {
        Assert.AreEqual(expected, IgnoreRule.Glob(pattern, text));
    }
}

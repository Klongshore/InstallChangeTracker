using InstallChangeTracker.Core.Diffing;
using InstallChangeTracker.Core.Model;
using InstallChangeTracker.Core.Reports;
using static InstallChangeTracker.Core.Tests.Build;

namespace InstallChangeTracker.Core.Tests;

[TestClass]
public sealed class DiffReportTests
{
    private static readonly TimeZoneInfo Eastern = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");

    private static SnapshotDiff Diff(params SnapshotItem[] after) =>
        SnapshotDiffer.Compare(
            Snapshot("Before Foo", new DateTimeOffset(2026, 12, 14, 14, 5, 0, TimeSpan.Zero)),
            Snapshot("After Foo", new DateTimeOffset(2026, 12, 14, 14, 20, 0, TimeSpan.Zero), after));

    [TestMethod]
    public void SnapshotTimesInUtc_ReportWritten_ShowsEasternTimeInIsoDate()
    {
        var md = DiffReport.ToMarkdown(Diff(), Eastern);

        StringAssert.Contains(md, "2026-12-14 09:05");
    }

    [TestMethod]
    public void AddedService_MarkdownWritten_GroupedUnderServicesWithUndoAdvice()
    {
        var md = DiffReport.ToMarkdown(Diff(Item(ItemCategory.Service, "FooUpdater", (Props.StartType, "Automatic"))), Eastern);

        StringAssert.Contains(md, "## Services (1)");
        StringAssert.Contains(md, "Set it to Manual");
    }

    [TestMethod]
    public void NameWithPipe_MarkdownWritten_PipeEscaped()
    {
        var md = DiffReport.ToMarkdown(Diff(Item(ItemCategory.FileSystem, "a|b")), Eastern);

        StringAssert.Contains(md, @"a\|b");
    }

    [TestMethod]
    public void NameWithMarkup_HtmlWritten_Encoded()
    {
        var html = DiffReport.ToHtml(Diff(Item(ItemCategory.FileSystem, "<script>alert(1)</script>")), Eastern);

        Assert.IsFalse(html.Contains("<script>", StringComparison.Ordinal));
    }

    [TestMethod]
    public void NoChanges_ReportWritten_SaysSo()
    {
        StringAssert.Contains(DiffReport.ToHtml(Diff(), Eastern), "No changes were found.");
    }

    [TestMethod]
    public void UndoOnlyProperties_DetailsListed_LeftOut()
    {
        var change = Diff(Item(ItemCategory.StartupEntry, @"HKCU\Run|Foo", (Props.Command, "foo.exe"), (Props.ApprovedPath, "x"))).Changes.Single();

        CollectionAssert.AreEqual(new[] { ("Command", "foo.exe") }, ChangeText.Details(change).ToArray());
    }
}

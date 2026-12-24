using InstallChangeTracker.Core.Model;
using InstallChangeTracker.Core.Snapshots;
using Moq;
using static InstallChangeTracker.Core.Tests.Build;

namespace InstallChangeTracker.Core.Tests;

[TestClass]
public sealed class SnapshotTakerTests
{
    private static Mock<ISnapshotCollector> Collector(ItemCategory category, Action<ICollectorSink> collect)
    {
        var mock = new Mock<ISnapshotCollector>();
        mock.SetupGet(c => c.Category).Returns(category);
        mock.Setup(c => c.Collect(It.IsAny<ICollectorSink>(), It.IsAny<CancellationToken>()))
            .Callback<ICollectorSink, CancellationToken>((sink, _) => collect(sink));
        return mock;
    }

    private static SnapshotTaker Taker(params Mock<ISnapshotCollector>[] collectors)
    {
        var info = new Mock<ISystemInfo>();
        info.SetupGet(i => i.IsElevated).Returns(true);
        var time = new Mock<TimeProvider>();
        time.Setup(t => t.GetUtcNow()).Returns(Morning);
        time.SetupGet(t => t.LocalTimeZone).Returns(TimeZoneInfo.Utc);
        return new SnapshotTaker(collectors.Select(c => c.Object), info.Object, time.Object);
    }

    [TestMethod]
    public void OneCollectorThrows_SnapshotTaken_OthersStillCollectedAndProblemRecorded()
    {
        var broken = Collector(ItemCategory.ScheduledTask, _ => throw new InvalidOperationException("COM failed"));
        var services = Collector(ItemCategory.Service, s => s.Add(Item(ItemCategory.Service, "Foo")));

        var snapshot = Taker(broken, services).Take("test");

        Assert.AreEqual("Foo", snapshot.Items.Single().Key);
        StringAssert.Contains(snapshot.Problems.Single().Message, "COM failed");
    }

    [TestMethod]
    public void CollectorAddsSameKeyTwiceInDifferentCase_SnapshotTaken_KeptOnce()
    {
        var files = Collector(ItemCategory.FileSystem, s =>
        {
            s.Add(Item(ItemCategory.FileSystem, @"%ProgramFiles%\Foo"));
            s.Add(Item(ItemCategory.FileSystem, @"%PROGRAMFILES%\FOO"));
        });

        var snapshot = Taker(files).Take("test");

        Assert.AreEqual(1, snapshot.Items.Count);
    }

    [TestMethod]
    public void CollectorRan_SnapshotTaken_CategoryAndElevationRecorded()
    {
        var snapshot = Taker(Collector(ItemCategory.Driver, _ => { })).Take("test");

        Assert.AreEqual((ItemCategory.Driver, true), (snapshot.Categories.Single(), snapshot.WasElevated));
    }
}

using InstallChangeTracker.Core.Watching;
using Moq;

namespace InstallChangeTracker.Core.Tests;

[TestClass]
public sealed class InstallerWatcherTests
{
    private DateTimeOffset _now = new(2026, 12, 14, 15, 0, 0, TimeSpan.Zero);
    private InstallerWatcher _watcher = null!;

    [TestInitialize]
    public void SetUp()
    {
        var time = new Mock<TimeProvider>();
        time.Setup(t => t.GetUtcNow()).Returns(() => _now);
        _watcher = new InstallerWatcher(time.Object, TimeSpan.FromSeconds(15), ["7z2409-x64"]);
    }

    private static ProcessInfo User(string name) => new(100, name, 1);

    [TestMethod]
    public void SetupExeAppears_Observed_InstallerStarted()
    {
        var e = _watcher.Observe([User("explorer"), User("FooSetup")]);

        Assert.AreEqual(WatchEventKind.InstallerStarted, e!.Kind);
    }

    [TestMethod]
    public void InstallerStillRunning_ObservedAgain_NoSecondEvent()
    {
        _watcher.Observe([User("FooSetup")]);

        Assert.IsNull(_watcher.Observe([User("FooSetup")]));
    }

    [TestMethod]
    public void InstallerGoneForLessThanSettleTime_Observed_NotFinishedYet()
    {
        _watcher.Observe([User("FooSetup")]);
        _watcher.Observe([]);
        _now = _now.AddSeconds(10);

        Assert.IsNull(_watcher.Observe([]));
    }

    [TestMethod]
    public void InstallerGoneForSettleTime_Observed_FinishedWithItsName()
    {
        _watcher.Observe([User("FooSetup")]);
        _watcher.Observe([]);
        _now = _now.AddSeconds(16);

        var e = _watcher.Observe([]);

        Assert.AreEqual(WatchEventKind.InstallFinished, e!.Kind);
        CollectionAssert.AreEqual(new[] { "FooSetup" }, e.InstallerNames.ToArray());
    }

    [TestMethod]
    public void SecondInstallerStartsWhileSettling_Observed_CountsAsOneInstall()
    {
        _watcher.Observe([User("FooSetup")]);
        _watcher.Observe([]);
        _now = _now.AddSeconds(10);
        _watcher.Observe([User("msiexec")]);
        _watcher.Observe([]);
        _now = _now.AddSeconds(16);

        var e = _watcher.Observe([]);

        CollectionAssert.AreEqual(new[] { "FooSetup", "msiexec" }, e!.InstallerNames.ToArray());
    }

    [TestMethod]
    public void WindowsInstallerServiceInSessionZero_Observed_Ignored()
    {
        Assert.IsNull(_watcher.Observe([new ProcessInfo(5, "msiexec", 0)]));
    }

    [TestMethod]
    [DataRow("TrustedInstaller")]
    [DataRow("explorer")]
    [DataRow("InstallChangeTracker")]
    public void NonInstallerName_Checked_NotAnInstaller(string name)
    {
        Assert.IsFalse(_watcher.IsInstaller(User(name)));
    }

    [TestMethod]
    [DataRow("msiexec")]
    [DataRow("ChromeSetup")]
    [DataRow("unins000")]
    [DataRow("node-v22-x64-installer")]
    [DataRow("7z2409-x64")]
    public void InstallerName_Checked_IsAnInstaller(string name)
    {
        Assert.IsTrue(_watcher.IsInstaller(User(name)));
    }
}

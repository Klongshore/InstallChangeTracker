using InstallChangeTracker.Core.Model;
using InstallChangeTracker.Core.Undo;
using Moq;

namespace InstallChangeTracker.Core.Tests;

[TestClass]
public sealed class UndoRunnerTests
{
    private static readonly RegValueRef MachinePath =
        new(RegHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment", "Path", RegView.Registry64);

    private static readonly RegValueRef Approved =
        new(RegHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", "Foo", RegView.Registry64);

    private Mock<ISystemEditor> _editor = null!;
    private string _backup = null!;
    private UndoRunner _runner = null!;

    [TestInitialize]
    public void SetUp()
    {
        _editor = new Mock<ISystemEditor>();
        _editor.SetupGet(e => e.IsElevated).Returns(true);
        _editor.Setup(e => e.CreateRestorePoint(It.IsAny<string>())).Returns(new RestorePointResult(true, "Made."));
        var time = new Mock<TimeProvider>();
        time.Setup(t => t.GetUtcNow()).Returns(new DateTimeOffset(2026, 12, 14, 15, 0, 0, TimeSpan.Zero));
        time.SetupGet(t => t.LocalTimeZone).Returns(TimeZoneInfo.Utc);
        _backup = Path.Combine(Path.GetTempPath(), "ict-tests-" + Guid.NewGuid().ToString("N"));
        _runner = new UndoRunner(_editor.Object, time.Object);
    }

    [TestCleanup]
    public void TearDown()
    {
        if (Directory.Exists(_backup))
        {
            Directory.Delete(_backup, recursive: true);
        }
    }

    private UndoRunOptions Options(bool restorePoint = true, bool continueWithout = false) =>
        new() { BackupFolder = _backup, CreateRestorePoint = restorePoint, ContinueWithoutRestorePoint = continueWithout };

    private static UndoStep ServiceStep(bool admin = true) => new()
    {
        Kind = UndoStepKind.SetServiceStartType,
        Target = "FooUpdater",
        StartType = ServiceStartType.Manual,
        NeedsAdmin = admin,
        Description = "Set FooUpdater to Manual",
    };

    private static UndoStep DisableStartup() => new()
    {
        Kind = UndoStepKind.SetRegistryValue,
        Value = Approved,
        Data = new RegData(RegKind.Binary, UndoPlanner.StartupDisabledData),
        Description = "Turn off Foo",
    };

    [TestMethod]
    public void AutomaticService_StepApplied_SetToManual()
    {
        _editor.Setup(e => e.GetServiceStartType("FooUpdater")).Returns(ServiceStartType.Automatic);

        _runner.Apply([ServiceStep()], Options());

        _editor.Verify(e => e.SetServiceStartType("FooUpdater", ServiceStartType.Manual));
    }

    [TestMethod]
    public void AutomaticService_StepApplied_JournalCanPutAutomaticBack()
    {
        _editor.Setup(e => e.GetServiceStartType("FooUpdater")).Returns(ServiceStartType.Automatic);

        var journal = _runner.Apply([ServiceStep()], Options());

        Assert.AreEqual(ServiceStartType.Automatic, journal.Entries.Single().Inverse!.StartType);
    }

    [TestMethod]
    public void AdminStepWhileNotElevated_Applied_NothingChangedAndNoRestorePoint()
    {
        _editor.SetupGet(e => e.IsElevated).Returns(false);

        var journal = _runner.Apply([ServiceStep()], Options());

        Assert.AreEqual(RunStatus.NeedsAdmin, journal.Status);
        _editor.Verify(e => e.CreateRestorePoint(It.IsAny<string>()), Times.Never);
        _editor.Verify(e => e.SetServiceStartType(It.IsAny<string>(), It.IsAny<ServiceStartType>()), Times.Never);
    }

    [TestMethod]
    public void RestorePointRefused_AppliedWithoutPermissionToContinue_NothingChanged()
    {
        _editor.Setup(e => e.CreateRestorePoint(It.IsAny<string>())).Returns(new RestorePointResult(false, "System Restore is off."));

        var journal = _runner.Apply([DisableStartup()], Options());

        Assert.AreEqual(RunStatus.NoRestorePoint, journal.Status);
        _editor.Verify(e => e.WriteValue(It.IsAny<RegValueRef>(), It.IsAny<RegData>()), Times.Never);
    }

    [TestMethod]
    public void RestorePointRefused_AppliedWithPermissionToContinue_ChangeMade()
    {
        _editor.Setup(e => e.CreateRestorePoint(It.IsAny<string>())).Returns(new RestorePointResult(false, "System Restore is off."));

        var journal = _runner.Apply([DisableStartup()], Options(continueWithout: true));

        Assert.AreEqual((RunStatus.Finished, 1), (journal.Status, journal.DoneCount));
    }

    [TestMethod]
    public void RegistryStep_Applied_KeyBackedUpBeforeValueWritten()
    {
        var order = new List<string>();
        _editor.Setup(e => e.ExportRegistryKey(It.IsAny<RegHive>(), It.IsAny<string>(), It.IsAny<RegView>(), It.IsAny<string>()))
            .Callback(() => order.Add("backup"));
        _editor.Setup(e => e.WriteValue(It.IsAny<RegValueRef>(), It.IsAny<RegData>())).Callback(() => order.Add("write"));

        _runner.Apply([DisableStartup()], Options());

        CollectionAssert.AreEqual(new[] { "backup", "write" }, order);
    }

    [TestMethod]
    public void BackupThrows_Applied_NothingChanged()
    {
        _editor.Setup(e => e.ExportRegistryKey(It.IsAny<RegHive>(), It.IsAny<string>(), It.IsAny<RegView>(), It.IsAny<string>()))
            .Throws(new IOException("Disk full"));

        var journal = _runner.Apply([DisableStartup()], Options());

        Assert.AreEqual(RunStatus.BackupFailed, journal.Status);
        _editor.Verify(e => e.WriteValue(It.IsAny<RegValueRef>(), It.IsAny<RegData>()), Times.Never);
    }

    [TestMethod]
    public void TaskStep_Applied_TaskDefinitionBackedUp()
    {
        _editor.Setup(e => e.GetTaskEnabled(@"\FooUpdate")).Returns(true);
        var step = new UndoStep { Kind = UndoStepKind.SetTaskEnabled, Target = @"\FooUpdate", Enable = false, Description = "x" };

        _runner.Apply([step], Options());

        _editor.Verify(e => e.ExportTask(@"\FooUpdate", It.Is<string>(f => f.StartsWith(_backup))));
    }

    [TestMethod]
    public void StartupApprovalValueMissing_DisabledThenReverted_ValueDeletedAgain()
    {
        _editor.Setup(e => e.ReadValue(Approved)).Returns((RegData?)null);
        var journal = _runner.Apply([DisableStartup()], Options());
        _editor.Setup(e => e.ReadValue(Approved)).Returns(new RegData(RegKind.Binary, UndoPlanner.StartupDisabledData));

        _runner.Revert(journal);

        _editor.Verify(e => e.DeleteValue(Approved));
    }

    [TestMethod]
    public void ValueAlreadyAsWanted_Applied_NotWrittenAndNothingToRevert()
    {
        _editor.Setup(e => e.ReadValue(Approved)).Returns(new RegData(RegKind.Binary, UndoPlanner.StartupDisabledData));

        var journal = _runner.Apply([DisableStartup()], Options());

        Assert.AreEqual(StepOutcome.AlreadyDone, journal.Entries.Single().Outcome);
        Assert.IsFalse(journal.CanRevert);
    }

    [TestMethod]
    public void PathWithInstallerFolder_EntryRemoved_RestOfPathWrittenWithSameKind()
    {
        _editor.Setup(e => e.ReadValue(MachinePath)).Returns(new RegData(RegKind.ExpandString, @"%SystemRoot%\system32;C:\Foo\bin"));
        var step = new UndoStep
        {
            Kind = UndoStepKind.RemovePathEntry, Value = MachinePath, Text = @"C:\Foo\bin", NeedsAdmin = true,
            TouchesEnvironment = true, Description = "x",
        };

        _runner.Apply([step], Options());

        _editor.Verify(e => e.WriteValue(MachinePath, new RegData(RegKind.ExpandString, @"%SystemRoot%\system32")));
    }

    [TestMethod]
    public void PathEntryRemoved_Reverted_WholeOldPathPutBack()
    {
        var old = new RegData(RegKind.ExpandString, @"%SystemRoot%\system32;C:\Foo\bin");
        _editor.Setup(e => e.ReadValue(MachinePath)).Returns(old);
        var step = new UndoStep { Kind = UndoStepKind.RemovePathEntry, Value = MachinePath, Text = @"C:\Foo\bin", Description = "x" };
        var journal = _runner.Apply([step], Options());
        _editor.Setup(e => e.ReadValue(MachinePath)).Returns(new RegData(RegKind.ExpandString, @"%SystemRoot%\system32"));

        _runner.Revert(journal);

        _editor.Verify(e => e.WriteValue(MachinePath, old));
    }

    [TestMethod]
    public void EnvironmentChanged_Applied_RunningProgramsTold()
    {
        _editor.Setup(e => e.ReadValue(MachinePath)).Returns(new RegData(RegKind.ExpandString, @"C:\Foo\bin"));
        var step = new UndoStep { Kind = UndoStepKind.RemovePathEntry, Value = MachinePath, Text = @"C:\Foo\bin", TouchesEnvironment = true, Description = "x" };

        _runner.Apply([step], Options());

        _editor.Verify(e => e.BroadcastEnvironmentChange(), Times.Once);
    }

    [TestMethod]
    public void OneStepThrows_Applied_LaterStepsStillRun()
    {
        _editor.Setup(e => e.GetServiceStartType("FooUpdater")).Returns(ServiceStartType.Automatic);
        _editor.Setup(e => e.SetServiceStartType("FooUpdater", It.IsAny<ServiceStartType>())).Throws(new InvalidOperationException("Access is denied."));

        var journal = _runner.Apply([ServiceStep(), DisableStartup()], Options());

        Assert.AreEqual((1, 1), (journal.FailedCount, journal.DoneCount));
    }

    [TestMethod]
    public void ServiceGoneSinceSnapshot_Applied_FailsWithPlainReason()
    {
        _editor.Setup(e => e.GetServiceStartType("FooUpdater")).Returns(ServiceStartType.Unknown);

        var journal = _runner.Apply([ServiceStep()], Options());

        StringAssert.Contains(journal.Entries.Single().Error, "no longer exists");
    }

    [TestMethod]
    public void TwoChanges_Reverted_PutBackNewestFirst()
    {
        var order = new List<string>();
        _editor.Setup(e => e.GetServiceStartType("FooUpdater")).Returns(ServiceStartType.Automatic);
        var journal = _runner.Apply([ServiceStep(), DisableStartup()], Options());
        _editor.Setup(e => e.GetServiceStartType("FooUpdater")).Returns(ServiceStartType.Manual);
        _editor.Setup(e => e.SetServiceStartType(It.IsAny<string>(), It.IsAny<ServiceStartType>())).Callback(() => order.Add("service"));
        _editor.Setup(e => e.DeleteValue(It.IsAny<RegValueRef>())).Callback(() => order.Add("startup"));
        _editor.Setup(e => e.ReadValue(Approved)).Returns(new RegData(RegKind.Binary, UndoPlanner.StartupDisabledData));

        _runner.Revert(journal);

        CollectionAssert.AreEqual(new[] { "startup", "service" }, order);
    }

    [TestMethod]
    public void RunAlreadyReverted_RevertedAgain_NothingChanged()
    {
        _editor.Setup(e => e.GetServiceStartType("FooUpdater")).Returns(ServiceStartType.Automatic);
        var journal = _runner.Apply([ServiceStep()], Options());
        _editor.Setup(e => e.GetServiceStartType("FooUpdater")).Returns(ServiceStartType.Manual);
        _runner.Revert(journal);
        _editor.Invocations.Clear();

        _runner.Revert(journal);

        _editor.Verify(e => e.SetServiceStartType(It.IsAny<string>(), It.IsAny<ServiceStartType>()), Times.Never);
    }

    [TestMethod]
    public void RestorePointTurnedOff_Applied_NoRestorePointRequested()
    {
        _runner.Apply([DisableStartup()], Options(restorePoint: false));

        _editor.Verify(e => e.CreateRestorePoint(It.IsAny<string>()), Times.Never);
    }
}

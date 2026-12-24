using InstallChangeTracker.Core.Diffing;
using InstallChangeTracker.Core.Model;
using InstallChangeTracker.Core.Storage;
using InstallChangeTracker.Core.Undo;
using static InstallChangeTracker.Core.Tests.Build;

namespace InstallChangeTracker.Core.Tests;

[TestClass]
public sealed class JsonStoreTests
{
    private string _root = null!;
    private JsonStore _store = null!;

    [TestInitialize]
    public void SetUp()
    {
        _root = Path.Combine(Path.GetTempPath(), "ict-store-" + Guid.NewGuid().ToString("N"));
        _store = new JsonStore(_root);
    }

    [TestCleanup]
    public void TearDown() => Directory.Delete(_root, recursive: true);

    [TestMethod]
    public void SavedSnapshot_LoadedBack_ItemsAndPropertiesMatch()
    {
        _store.SaveSnapshot(Snapshot("s1", Item(ItemCategory.Service, "Foo", (Props.StartType, "Automatic"))));

        var loaded = _store.LoadSnapshot("s1");

        Assert.AreEqual("Automatic", loaded.Items.Single().Get("starttype"));
    }

    [TestMethod]
    public void TwoSnapshots_Listed_NewestFirst()
    {
        _store.SaveSnapshot(Snapshot("old", Morning));
        _store.SaveSnapshot(Snapshot("new", Morning.AddHours(1)));

        CollectionAssert.AreEqual(new[] { "new", "old" }, _store.ListSnapshots().Select(s => s.Id).ToArray());
    }

    [TestMethod]
    public void IndexFileDeleted_Listed_RebuiltFromSnapshots()
    {
        _store.SaveSnapshot(Snapshot("s1"));
        File.Delete(Path.Combine(_store.SnapshotsFolder, "index.json"));

        Assert.AreEqual("s1", new JsonStore(_root).ListSnapshots().Single().Id);
    }

    [TestMethod]
    public void SnapshotRenamed_Listed_ShowsNewLabel()
    {
        _store.SaveSnapshot(Snapshot("s1"));

        _store.RenameSnapshot("s1", "Before Zoom");

        Assert.AreEqual("Before Zoom", _store.ListSnapshots().Single().Label);
    }

    [TestMethod]
    public void SnapshotDeleted_Listed_Gone()
    {
        _store.SaveSnapshot(Snapshot("s1"));

        _store.DeleteSnapshot("s1");

        Assert.AreEqual(0, _store.ListSnapshots().Count);
    }

    [TestMethod]
    public void IdWithPathCharacters_Loaded_Rejected()
    {
        Assert.ThrowsExactly<ArgumentException>(() => _store.LoadSnapshot(@"..\..\secret"));
    }

    [TestMethod]
    public void SettingsWithIgnoreRule_SavedAndLoaded_RuleKept()
    {
        _store.SaveSettings(new AppSettings { IgnoreRules = [new IgnoreRule(ItemCategory.ScheduledTask, @"\Microsoft\*")] });

        Assert.AreEqual(new IgnoreRule(ItemCategory.ScheduledTask, @"\Microsoft\*"), _store.LoadSettings().IgnoreRules.Single());
    }

    [TestMethod]
    public void NoSettingsFile_Loaded_DefaultsToManualAndRestorePoint()
    {
        var settings = _store.LoadSettings();

        Assert.AreEqual((ServiceStartType.Manual, true), (settings.NewServiceStartType, settings.CreateRestorePoint));
    }

    [TestMethod]
    public void JournalWithInverseStep_SavedAndListed_InverseKept()
    {
        var inverse = new UndoStep { Kind = UndoStepKind.SetServiceStartType, Target = "Foo", StartType = ServiceStartType.Automatic, Description = "x" };
        var step = inverse with { StartType = ServiceStartType.Manual };
        _store.SaveJournal(new UndoJournal
        {
            Id = "j1", RanAt = Morning, Status = RunStatus.Finished, Entries = [new JournalEntry(step, StepOutcome.Done, inverse)],
        });

        Assert.AreEqual(ServiceStartType.Automatic, _store.ListJournals().Single().Entries.Single().Inverse!.StartType);
    }

    [TestMethod]
    public void TwoBackupFoldersSameSecond_Created_DifferentFolders()
    {
        Assert.AreNotEqual(_store.NewBackupFolder(Morning), _store.NewBackupFolder(Morning));
    }
}

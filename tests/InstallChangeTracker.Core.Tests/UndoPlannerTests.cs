using InstallChangeTracker.Core.Diffing;
using InstallChangeTracker.Core.Model;
using InstallChangeTracker.Core.Undo;
using static InstallChangeTracker.Core.Tests.Build;

namespace InstallChangeTracker.Core.Tests;

[TestClass]
public sealed class UndoPlannerTests
{
    private static Change Added(SnapshotItem item) =>
        new() { Category = item.Category, Key = item.Key, DisplayName = item.DisplayName, Kind = ChangeKind.Added, After = item };

    private static Change Removed(SnapshotItem item) =>
        new() { Category = item.Category, Key = item.Key, DisplayName = item.DisplayName, Kind = ChangeKind.Removed, Before = item };

    private static Change Modified(SnapshotItem before, SnapshotItem after) =>
        SnapshotDiffer.Compare(Snapshot("b", before), Snapshot("a", Morning.AddMinutes(1), after)).Changes.Single();

    private static SnapshotItem Service(string start) =>
        Item(ItemCategory.Service, "FooUpdater", (Props.ServiceName, "FooUpdater"), (Props.StartType, start));

    private static SnapshotItem RunEntry(string hive, string enabled = PropValues.True) => Item(ItemCategory.StartupEntry, $@"{hive}\Run|Foo",
        (Props.StartupKind, PropValues.StartupRunKey),
        (Props.ApprovedHive, hive),
        (Props.ApprovedPath, @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run"),
        (Props.ApprovedValueName, "Foo"),
        (Props.Enabled, enabled));

    [TestMethod]
    public void AutomaticServiceAdded_Proposed_SetsItToManualByDefault()
    {
        var proposal = UndoPlanner.Propose(Added(Service("Automatic")));

        var step = proposal.Steps.Single();
        Assert.AreEqual((UndoStepKind.SetServiceStartType, "FooUpdater", ServiceStartType.Manual), (step.Kind, step.Target, step.StartType));
    }

    [TestMethod]
    public void AutomaticServiceAddedAndDisabledChosen_Proposed_SetsItToDisabled()
    {
        var proposal = UndoPlanner.Propose(Added(Service("AutomaticDelayed")), new UndoOptions { NewServiceStartType = ServiceStartType.Disabled });

        Assert.AreEqual(ServiceStartType.Disabled, proposal.Steps.Single().StartType);
    }

    [TestMethod]
    public void ManualServiceAdded_Proposed_NothingToDo()
    {
        var proposal = UndoPlanner.Propose(Added(Service("Manual")));

        Assert.AreEqual(UndoAvailability.NothingToDo, proposal.Availability);
    }

    [TestMethod]
    public void ServiceSwitchedFromManualToAutomatic_Proposed_RestoresManual()
    {
        var proposal = UndoPlanner.Propose(Modified(Service("Manual"), Service("Automatic")));

        Assert.AreEqual(ServiceStartType.Manual, proposal.Steps.Single().StartType);
    }

    [TestMethod]
    public void BootStartServiceAdded_Proposed_ReportOnly()
    {
        var proposal = UndoPlanner.Propose(Added(Service("Boot")));

        Assert.AreEqual(UndoAvailability.ReportOnly, proposal.Availability);
    }

    [TestMethod]
    public void AnyServiceStep_Proposed_NeedsAdmin()
    {
        var proposal = UndoPlanner.Propose(Added(Service("Automatic")));

        Assert.IsTrue(proposal.NeedsAdmin);
    }

    [TestMethod]
    public void UserRunEntryAdded_Proposed_WritesTaskManagerDisabledMarkerWithoutAdmin()
    {
        var proposal = UndoPlanner.Propose(Added(RunEntry("HKCU")));

        var step = proposal.Steps.Single();
        Assert.AreEqual(new RegValueRef(RegHive.CurrentUser, @"Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run", "Foo", RegView.Registry64), step.Value);
        Assert.AreEqual(new RegData(RegKind.Binary, "030000000000000000000000"), step.Data);
        Assert.IsFalse(step.NeedsAdmin);
    }

    [TestMethod]
    public void MachineRunEntryAdded_Proposed_NeedsAdmin()
    {
        var proposal = UndoPlanner.Propose(Added(RunEntry("HKLM")));

        Assert.IsTrue(proposal.NeedsAdmin);
    }

    [TestMethod]
    public void RunEntryAddedAlreadyDisabled_Proposed_NothingToDo()
    {
        var proposal = UndoPlanner.Propose(Added(RunEntry("HKCU", PropValues.False)));

        Assert.AreEqual(UndoAvailability.NothingToDo, proposal.Availability);
    }

    [TestMethod]
    [DataRow(PropValues.StartupRunOnce)]
    [DataRow(PropValues.StartupPolicy)]
    [DataRow(PropValues.StartupWinlogon)]
    public void RiskyStartupKindAdded_Proposed_ReportOnly(string kind)
    {
        var item = Item(ItemCategory.StartupEntry, @"HKLM\Winlogon|Shell", (Props.StartupKind, kind));

        var proposal = UndoPlanner.Propose(Added(item));

        Assert.AreEqual(UndoAvailability.ReportOnly, proposal.Availability);
    }

    [TestMethod]
    public void EnabledTaskAdded_Proposed_DisablesTaskByPath()
    {
        var task = Item(ItemCategory.ScheduledTask, @"\FooUpdate", (Props.TaskPath, @"\FooUpdate"), (Props.Enabled, PropValues.True));

        var step = UndoPlanner.Propose(Added(task)).Steps.Single();

        Assert.AreEqual((UndoStepKind.SetTaskEnabled, @"\FooUpdate", (bool?)false), (step.Kind, step.Target, step.Enable));
    }

    [TestMethod]
    public void TaskSwitchedFromOffToOn_Proposed_TurnsItBackOff()
    {
        var off = Item(ItemCategory.ScheduledTask, @"\Foo", (Props.TaskPath, @"\Foo"), (Props.Enabled, PropValues.False));
        var on = Item(ItemCategory.ScheduledTask, @"\Foo", (Props.TaskPath, @"\Foo"), (Props.Enabled, PropValues.True));

        var proposal = UndoPlanner.Propose(Modified(off, on));

        Assert.AreEqual(false, proposal.Steps.Single().Enable);
    }

    [TestMethod]
    public void RemovedTask_Proposed_ReportOnly()
    {
        var task = Item(ItemCategory.ScheduledTask, @"\Foo", (Props.TaskPath, @"\Foo"), (Props.Enabled, PropValues.True));

        Assert.AreEqual(UndoAvailability.ReportOnly, UndoPlanner.Propose(Removed(task)).Availability);
    }

    [TestMethod]
    public void FirewallRuleAdded_Proposed_TurnsOffRuleById()
    {
        var rule = Item(ItemCategory.FirewallRule, "{ABC}", (Props.RuleId, "{ABC}"), (Props.Enabled, PropValues.True));

        var step = UndoPlanner.Propose(Added(rule)).Steps.Single();

        Assert.AreEqual((UndoStepKind.SetFirewallRuleEnabled, "{ABC}", (bool?)false), (step.Kind, step.Target, step.Enable));
    }

    [TestMethod]
    public void ContextMenuHandlerAdded_Proposed_AddsClsidToBlockedList()
    {
        var handler = Item(ItemCategory.ShellExtension, @"Handler|HKLM\*\ContextMenuHandlers\Foo",
            (Props.ShellKind, PropValues.ShellHandler), (Props.Clsid, "{0a1b2c3d-0000-0000-0000-000000000001}"));

        var step = UndoPlanner.Propose(Added(handler)).Steps.Single();

        Assert.AreEqual(new RegValueRef(RegHive.LocalMachine, UndoPlanner.ShellBlockedKey, "{0A1B2C3D-0000-0000-0000-000000000001}", RegView.Registry64), step.Value);
    }

    [TestMethod]
    public void UserRightClickVerbAdded_Proposed_AddsLegacyDisableWithoutAdmin()
    {
        var verb = Item(ItemCategory.ShellExtension, @"Verb|HKCU\Directory\shell\foo",
            (Props.ShellKind, PropValues.ShellVerb), (Props.VerbHive, "HKCU"), (Props.VerbPath, @"Software\Classes\Directory\shell\foo"), (Props.Enabled, PropValues.True));

        var step = UndoPlanner.Propose(Added(verb)).Steps.Single();

        Assert.AreEqual((@"Software\Classes\Directory\shell\foo", "LegacyDisable", false), (step.Value!.KeyPath, step.Value.ValueName, step.NeedsAdmin));
    }

    [TestMethod]
    public void HandlerAndApprovalWithSameClsid_StepsBuilt_BlockedOnlyOnce()
    {
        const string clsid = "{0A1B2C3D-0000-0000-0000-000000000001}";
        var handler = Item(ItemCategory.ShellExtension, "Handler|x", (Props.ShellKind, PropValues.ShellHandler), (Props.Clsid, clsid));
        var approved = Item(ItemCategory.ShellExtension, "Approved|x", (Props.ShellKind, PropValues.ShellApproved), (Props.Clsid, clsid));

        var steps = UndoPlanner.Steps([UndoPlanner.Propose(Added(handler)), UndoPlanner.Propose(Added(approved))]);

        Assert.AreEqual(1, steps.Count);
    }

    [TestMethod]
    public void MachinePathEntryAdded_Proposed_RemovesJustThatEntry()
    {
        var entry = Item(ItemCategory.EnvironmentVariable, @"Machine|Path|c:\foo\bin",
            (Props.EnvKind, PropValues.EnvPathEntry), (Props.Hive, "HKLM"),
            (Props.RegistryPath, @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment"),
            (Props.ValueName, "Path"), (Props.PathEntry, @"C:\Foo\bin"), (Props.ValueKind, "ExpandString"));

        var step = UndoPlanner.Propose(Added(entry)).Steps.Single();

        Assert.AreEqual((UndoStepKind.RemovePathEntry, @"C:\Foo\bin", true, true), (step.Kind, step.Text, step.NeedsAdmin, step.TouchesEnvironment));
    }

    [TestMethod]
    public void UserVariableChanged_Proposed_RestoresOldValueAndKind()
    {
        SnapshotItem Var(string value, string kind) => Item(ItemCategory.EnvironmentVariable, "User|FOO_HOME",
            (Props.EnvKind, PropValues.EnvVariable), (Props.Hive, "HKCU"), (Props.RegistryPath, "Environment"),
            (Props.ValueName, "FOO_HOME"), (Props.Value, value), (Props.ValueKind, kind));

        var step = UndoPlanner.Propose(Modified(Var(@"%USERPROFILE%\foo", "ExpandString"), Var(@"C:\foo2", "String"))).Steps.Single();

        Assert.AreEqual(new RegData(RegKind.ExpandString, @"%USERPROFILE%\foo"), step.Data);
    }

    [TestMethod]
    public void UserVariableAdded_Proposed_DeletesIt()
    {
        var variable = Item(ItemCategory.EnvironmentVariable, "User|FOO", (Props.EnvKind, PropValues.EnvVariable),
            (Props.Hive, "HKCU"), (Props.RegistryPath, "Environment"), (Props.ValueName, "FOO"), (Props.Value, "1"));

        Assert.AreEqual(UndoStepKind.DeleteRegistryValue, UndoPlanner.Propose(Added(variable)).Steps.Single().Kind);
    }

    [TestMethod]
    [DataRow(ItemCategory.InstalledProgram)]
    [DataRow(ItemCategory.Driver)]
    [DataRow(ItemCategory.FileAssociation)]
    [DataRow(ItemCategory.BrowserExtension)]
    [DataRow(ItemCategory.FileSystem)]
    public void ReportOnlyCategoryAdded_Proposed_NoSteps(ItemCategory category)
    {
        var proposal = UndoPlanner.Propose(Added(Item(category, "x", (Props.StartType, "Automatic"))));

        Assert.AreEqual((UndoAvailability.ReportOnly, 0), (proposal.Availability, proposal.Steps.Count));
    }

    [TestMethod]
    public void ReportOnlyAndUndoableChosen_StepsBuilt_OnlyUndoableStepsKept()
    {
        var program = UndoPlanner.Propose(Added(Item(ItemCategory.InstalledProgram, "Foo")));
        var service = UndoPlanner.Propose(Added(Service("Automatic")));

        var steps = UndoPlanner.Steps([program, service]);

        Assert.AreEqual(UndoStepKind.SetServiceStartType, steps.Single().Kind);
    }
}

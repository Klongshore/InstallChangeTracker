using InstallChangeTracker.Core.Model;

namespace InstallChangeTracker.Core.Undo;

public sealed record UndoRunOptions
{
    public bool CreateRestorePoint { get; init; } = true;

    /// <summary>Go on with only the registry backup if Windows won't make a restore point.</summary>
    public bool ContinueWithoutRestorePoint { get; init; }

    /// <summary>Folder for .reg and task backups. Created if missing.</summary>
    public required string BackupFolder { get; init; }
}

/// <summary>
/// Applies undo steps through <see cref="ISystemEditor"/>. Before each step it reads the current state so the
/// journal can put it back exactly; before any step it makes a restore point (if asked) and backs up every
/// registry key and task it is about to touch. If the backup can't be made, nothing is changed.
/// </summary>
public sealed class UndoRunner(ISystemEditor editor, TimeProvider time)
{
    public const string RestorePointDescription = "Install Change Tracker undo";

    public UndoJournal Apply(IReadOnlyList<UndoStep> steps, UndoRunOptions options)
    {
        var id = NewId();
        if (steps.Any(s => s.NeedsAdmin) && !editor.IsElevated)
        {
            return Stopped(id, RunStatus.NeedsAdmin, "Some of these changes need administrator rights. Nothing was changed.");
        }

        RestorePointResult? restorePoint = null;
        if (options.CreateRestorePoint && steps.Count > 0)
        {
            restorePoint = editor.CreateRestorePoint(RestorePointDescription);
            if (!restorePoint.Created && !options.ContinueWithoutRestorePoint)
            {
                return Stopped(id, RunStatus.NoRestorePoint,
                    "Windows didn't make a restore point, so nothing was changed. " + restorePoint.Message, restorePoint);
            }
        }

        var backupFiles = new List<string>();
        try
        {
            Directory.CreateDirectory(options.BackupFolder);
            BackUp(steps, options.BackupFolder, backupFiles);
        }
        catch (Exception ex)
        {
            return Stopped(id, RunStatus.BackupFailed, "The backup couldn't be written, so nothing was changed. " + ex.Message, restorePoint);
        }

        var entries = Run(steps);
        return new UndoJournal
        {
            Id = id,
            RanAt = time.GetLocalNow(),
            Status = RunStatus.Finished,
            Message = Summary(entries),
            RestorePointCreated = restorePoint?.Created ?? false,
            RestorePointMessage = restorePoint?.Message,
            BackupFolder = options.BackupFolder,
            BackupFiles = backupFiles,
            Entries = entries,
        };
    }

    /// <summary>Puts back what <paramref name="journal"/> changed, newest step first.</summary>
    public UndoJournal Revert(UndoJournal journal)
    {
        var inverses = journal.Entries
            .Where(e => e.Outcome == StepOutcome.Done && e.Inverse is not null)
            .Select(e => e.Inverse!)
            .Reverse()
            .ToList();
        var id = NewId();
        if (!journal.CanRevert)
        {
            return Stopped(id, RunStatus.Finished, "There's nothing left to put back from that run.", revertOf: journal.Id);
        }

        if (inverses.Any(s => s.NeedsAdmin) && !editor.IsElevated)
        {
            return Stopped(id, RunStatus.NeedsAdmin, "Putting these back needs administrator rights. Nothing was changed.", revertOf: journal.Id);
        }

        var entries = Run(inverses);
        if (entries.All(e => e.Outcome != StepOutcome.Failed))
        {
            journal.RevertedAt = time.GetLocalNow();
        }

        return new UndoJournal
        {
            Id = id,
            RanAt = time.GetLocalNow(),
            Status = RunStatus.Finished,
            Message = Summary(entries),
            RevertOf = journal.Id,
            Entries = entries,
        };
    }

    private List<JournalEntry> Run(IReadOnlyList<UndoStep> steps)
    {
        var entries = new List<JournalEntry>();
        foreach (var step in steps)
        {
            try
            {
                entries.Add(Execute(step));
            }
            catch (Exception ex)
            {
                entries.Add(new JournalEntry(step, StepOutcome.Failed, null, ex.Message));
            }
        }

        if (entries.Any(e => e.Outcome == StepOutcome.Done && e.Step.TouchesEnvironment))
        {
            try
            {
                editor.BroadcastEnvironmentChange();
            }
            catch
            {
                // Programs started later still see the change; this only nudges running ones.
            }
        }

        return entries;
    }

    private JournalEntry Execute(UndoStep step)
    {
        switch (step.Kind)
        {
            case UndoStepKind.SetRegistryValue:
            {
                var value = Need(step.Value);
                var data = Need(step.Data);
                var old = editor.ReadValue(value);
                if (old == data)
                {
                    return new JournalEntry(step, StepOutcome.AlreadyDone, null);
                }

                editor.WriteValue(value, data);
                return new JournalEntry(step, StepOutcome.Done, RestoreValue(step, value, old));
            }

            case UndoStepKind.DeleteRegistryValue:
            {
                var value = Need(step.Value);
                var old = editor.ReadValue(value);
                if (old is null)
                {
                    return new JournalEntry(step, StepOutcome.AlreadyDone, null);
                }

                editor.DeleteValue(value);
                return new JournalEntry(step, StepOutcome.Done, RestoreValue(step, value, old));
            }

            case UndoStepKind.RemovePathEntry:
            {
                var value = Need(step.Value);
                var entry = Need(step.Text);
                var old = editor.ReadValue(value);
                if (old is null || !PathList.Contains(old.Data, entry))
                {
                    return new JournalEntry(step, StepOutcome.AlreadyDone, null);
                }

                editor.WriteValue(value, old with { Data = PathList.Remove(old.Data, entry) });
                return new JournalEntry(step, StepOutcome.Done, RestoreValue(step, value, old));
            }

            case UndoStepKind.SetServiceStartType:
            {
                var name = Need(step.Target);
                var wanted = Need(step.StartType);
                var old = editor.GetServiceStartType(name);
                if (old == ServiceStartType.Unknown)
                {
                    return new JournalEntry(step, StepOutcome.Failed, null, $"The service \"{name}\" no longer exists.");
                }

                if (old == wanted)
                {
                    return new JournalEntry(step, StepOutcome.AlreadyDone, null);
                }

                editor.SetServiceStartType(name, wanted);
                return new JournalEntry(step, StepOutcome.Done, step with
                {
                    StartType = old,
                    Description = $"Set the service \"{name}\" back to {ServiceStartTypes.Describe(old)}",
                });
            }

            case UndoStepKind.SetTaskEnabled:
                return Toggle(step, "scheduled task", editor.GetTaskEnabled, editor.SetTaskEnabled);

            case UndoStepKind.SetFirewallRuleEnabled:
                return Toggle(step, "firewall rule", editor.GetFirewallRuleEnabled, editor.SetFirewallRuleEnabled);

            default:
                throw new NotSupportedException($"Unknown step kind {step.Kind}.");
        }
    }

    private static JournalEntry Toggle(UndoStep step, string noun, Func<string, bool?> get, Action<string, bool> set)
    {
        var target = Need(step.Target);
        var wanted = Need(step.Enable);
        var old = get(target);
        if (old is null)
        {
            return new JournalEntry(step, StepOutcome.Failed, null, $"The {noun} \"{target}\" no longer exists.");
        }

        if (old == wanted)
        {
            return new JournalEntry(step, StepOutcome.AlreadyDone, null);
        }

        set(target, wanted);
        return new JournalEntry(step, StepOutcome.Done, step with
        {
            Enable = old,
            Description = $"Turn the {noun} \"{target}\" back {(old.Value ? "on" : "off")}",
        });
    }

    private static UndoStep RestoreValue(UndoStep step, RegValueRef value, RegData? old) => old is null
        ? new UndoStep
        {
            Kind = UndoStepKind.DeleteRegistryValue,
            Value = value,
            NeedsAdmin = step.NeedsAdmin,
            TouchesEnvironment = step.TouchesEnvironment,
            Description = $"Remove {value} again",
        }
        : new UndoStep
        {
            Kind = UndoStepKind.SetRegistryValue,
            Value = value,
            Data = old,
            NeedsAdmin = step.NeedsAdmin,
            TouchesEnvironment = step.TouchesEnvironment,
            Description = $"Put back the old value of {value}",
        };

    private void BackUp(IReadOnlyList<UndoStep> steps, string folder, List<string> files)
    {
        var keys = new HashSet<(RegHive, string, RegView)>();
        var tasks = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var step in steps)
        {
            switch (step.Kind)
            {
                case UndoStepKind.SetRegistryValue or UndoStepKind.DeleteRegistryValue or UndoStepKind.RemovePathEntry:
                    keys.Add((step.Value!.Hive, step.Value.KeyPath, step.Value.View));
                    break;
                case UndoStepKind.SetServiceStartType:
                    keys.Add((RegHive.LocalMachine, @"SYSTEM\CurrentControlSet\Services\" + step.Target, RegView.Registry64));
                    break;
                case UndoStepKind.SetFirewallRuleEnabled:
                    keys.Add((RegHive.LocalMachine, @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules", RegView.Registry64));
                    break;
                case UndoStepKind.SetTaskEnabled:
                    tasks.Add(step.Target!);
                    break;
            }
        }

        var n = 0;
        foreach (var (hive, path, view) in keys)
        {
            var file = Path.Combine(folder, $"{++n:00}-{(hive == RegHive.LocalMachine ? "HKLM" : "HKCU")}-{Safe(path)}.reg");
            editor.ExportRegistryKey(hive, path, view, file);
            files.Add(file);
        }

        foreach (var task in tasks)
        {
            var file = Path.Combine(folder, $"{++n:00}-task-{Safe(task)}.xml");
            editor.ExportTask(task, file);
            files.Add(file);
        }
    }

    internal static string Safe(string text)
    {
        var tail = text.Split('\\', StringSplitOptions.RemoveEmptyEntries).LastOrDefault() ?? "key";
        var clean = new string(tail.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' or '.' ? c : '_').ToArray());
        return clean.Length > 60 ? clean[..60] : clean;
    }

    private static string Summary(List<JournalEntry> entries)
    {
        var done = entries.Count(e => e.Outcome == StepOutcome.Done);
        var already = entries.Count(e => e.Outcome == StepOutcome.AlreadyDone);
        var failed = entries.Count(e => e.Outcome == StepOutcome.Failed);
        var parts = new List<string> { $"{done} change{(done == 1 ? "" : "s")} made" };
        if (already > 0)
        {
            parts.Add($"{already} already as wanted");
        }

        if (failed > 0)
        {
            parts.Add($"{failed} failed");
        }

        return string.Join(", ", parts) + ".";
    }

    private UndoJournal Stopped(string id, RunStatus status, string message, RestorePointResult? restorePoint = null, string? revertOf = null) => new()
    {
        Id = id,
        RanAt = time.GetLocalNow(),
        Status = status,
        Message = message,
        RestorePointCreated = restorePoint?.Created ?? false,
        RestorePointMessage = restorePoint?.Message,
        RevertOf = revertOf,
    };

    private string NewId() => time.GetLocalNow().ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6];

    private static T Need<T>(T? value) where T : class =>
        value ?? throw new InvalidOperationException("The step is missing information it needs.");

    private static T Need<T>(T? value) where T : struct =>
        value ?? throw new InvalidOperationException("The step is missing information it needs.");
}

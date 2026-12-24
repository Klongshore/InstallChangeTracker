using InstallChangeTracker.Core.Diffing;
using InstallChangeTracker.Core.Model;

namespace InstallChangeTracker.Core.Undo;

/// <summary>
/// Decides which changes can be safely reversed and how. It only proposes small, reversible edits:
/// disabling things, restoring a previous setting, or removing a value an installer added.
/// It never proposes deleting program files, registry keys or drivers.
/// </summary>
public static class UndoPlanner
{
    /// <summary>The Task Manager "disabled" marker for StartupApproved values: 0x03 then a zero timestamp.</summary>
    public const string StartupDisabledData = "030000000000000000000000";

    public const string ShellBlockedKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Shell Extensions\Blocked";

    public static UndoProposal Propose(Change change, UndoOptions? options = null)
    {
        options ??= new UndoOptions();
        return change.Category switch
        {
            ItemCategory.InstalledProgram => Report(change, change.Kind == ChangeKind.Removed
                ? "A program was removed. Reinstall it if you still need it."
                : "Programs aren't removed here. Uninstall it from Settings > Apps > Installed apps, or with its own uninstaller."),
            ItemCategory.Service => Service(change, options),
            ItemCategory.Driver => Report(change,
                "Drivers are only reported, because turning off the wrong one can stop Windows from starting. Uninstall the program that added it."),
            ItemCategory.StartupEntry => Startup(change),
            ItemCategory.ScheduledTask => Toggle(change, "scheduled task", c => new UndoStep
            {
                Kind = UndoStepKind.SetTaskEnabled,
                Target = c.Current.Get(Props.TaskPath) ?? c.Key,
                Enable = false,
                NeedsAdmin = true,
                Description = $"Disable the scheduled task \"{c.Key}\"",
            }),
            ItemCategory.ShellExtension => Shell(change),
            ItemCategory.FileAssociation => Report(change,
                "Windows protects default-app choices. Change it back in Settings > Apps > Default apps."),
            ItemCategory.BrowserExtension => Report(change,
                "Remove or turn it off from the browser's own Extensions page."),
            ItemCategory.EnvironmentVariable => Environment(change),
            ItemCategory.FirewallRule => Toggle(change, "firewall rule", c => new UndoStep
            {
                Kind = UndoStepKind.SetFirewallRuleEnabled,
                Target = c.Current.Get(Props.RuleId) ?? c.Key,
                Enable = false,
                NeedsAdmin = true,
                Description = $"Turn off the firewall rule \"{c.DisplayName}\"",
            }),
            ItemCategory.FileSystem => Report(change, change.Kind == ChangeKind.Removed
                ? "Files and folders are never restored or deleted by this app."
                : "Files and folders are never deleted by this app. Uninstall the program to remove them, or open the folder to look."),
            _ => Report(change, "This kind of change is only reported."),
        };
    }

    /// <summary>
    /// Turns the chosen proposals into one list of steps, dropping proposals that can't be undone
    /// and steps that would change the same thing twice.
    /// </summary>
    public static IReadOnlyList<UndoStep> Steps(IEnumerable<UndoProposal> chosen)
    {
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        return chosen.Where(p => p.CanUndo).SelectMany(p => p.Steps).Where(s => seen.Add(s.TargetKey)).ToList();
    }

    private static UndoProposal Service(Change change, UndoOptions options)
    {
        var name = change.Current.Get(Props.ServiceName) ?? change.Key;
        switch (change.Kind)
        {
            case ChangeKind.Added:
            {
                var now = ServiceStartTypes.Parse(change.After!.Get(Props.StartType));
                var target = options.NewServiceStartType == ServiceStartType.Disabled ? ServiceStartType.Disabled : ServiceStartType.Manual;
                if (now is ServiceStartType.Boot or ServiceStartType.System or ServiceStartType.Unknown)
                {
                    return Report(change, "This service starts with Windows itself, so it's only reported. Uninstall the program that added it.");
                }

                if (now == ServiceStartType.Disabled || now == target)
                {
                    return Nothing(change, $"It's already set to {ServiceStartTypes.Describe(now)}.");
                }

                if (now == ServiceStartType.Manual && target == ServiceStartType.Manual)
                {
                    return Nothing(change, "It's already Manual, so it only runs when something asks for it.");
                }

                return Available(change, $"Set it to {target} so it no longer starts by itself. Its files stay where they are.",
                    ServiceStep(name, target, $"Set the service \"{change.DisplayName}\" to {target}"));
            }

            case ChangeKind.Modified when change.PropertyChanges.Any(p => p.Name.Equals(Props.StartType, StringComparison.OrdinalIgnoreCase)):
            {
                var was = ServiceStartTypes.Parse(change.Before!.Get(Props.StartType));
                if (was is ServiceStartType.Boot or ServiceStartType.System or ServiceStartType.Unknown)
                {
                    return Report(change, "Its old start type can't be restored safely here.");
                }

                return Available(change, $"Set it back to {ServiceStartTypes.Describe(was)}.",
                    ServiceStep(name, was, $"Set the service \"{change.DisplayName}\" back to {ServiceStartTypes.Describe(was)}"));
            }

            case ChangeKind.Modified:
                return Report(change, "Only a service's start type can be changed back here.");

            default:
                return Report(change, "A service was removed. Reinstall the program that had it if you still need it.");
        }
    }

    private static UndoStep ServiceStep(string name, ServiceStartType type, string description) => new()
    {
        Kind = UndoStepKind.SetServiceStartType,
        Target = name,
        StartType = type,
        NeedsAdmin = true,
        Description = description,
    };

    private static UndoProposal Startup(Change change)
    {
        var item = change.Current;
        var kind = item.Get(Props.StartupKind);
        if (change.Kind == ChangeKind.Removed)
        {
            return Report(change, "A startup entry was removed. Add it back from the program's own settings if you want it.");
        }

        switch (kind)
        {
            case PropValues.StartupRunOnce:
                return Report(change, "This runs once at the next sign-in and then Windows removes it by itself.");
            case PropValues.StartupPolicy:
                return Report(change, "This was set by a policy, so it's only reported. Ask whoever manages this PC, or uninstall the program.");
            case PropValues.StartupWinlogon:
                return Report(change, "This controls how you sign in to Windows, so it's only reported. Changing it wrongly can stop you signing in.");
        }

        var hive = item.Get(Props.ApprovedHive);
        var path = item.Get(Props.ApprovedPath);
        var valueName = item.Get(Props.ApprovedValueName);
        if (hive is null || path is null || valueName is null)
        {
            return Report(change, "There's no safe way to turn this startup entry off here. Use Task Manager > Startup apps.");
        }

        var enabledNow = item.Get(Props.Enabled) != PropValues.False;
        var turnedOnByChange = change.Kind == ChangeKind.Added
            || change.PropertyChanges.Any(p => p.Name.Equals(Props.Enabled, StringComparison.OrdinalIgnoreCase) && p.After == PropValues.True);
        if (!enabledNow)
        {
            return Nothing(change, "It's already turned off in Task Manager's Startup apps.");
        }

        if (!turnedOnByChange)
        {
            return Report(change, "Only turning a startup entry off is offered here. Use Task Manager > Startup apps.");
        }

        var regHive = RegHives.Parse(hive);
        return Available(change,
            "Turn it off the same way Task Manager's Startup apps does. The entry stays, so you can turn it back on there.",
            new UndoStep
            {
                Kind = UndoStepKind.SetRegistryValue,
                Value = new RegValueRef(regHive, path, valueName, RegView.Registry64),
                Data = new RegData(RegKind.Binary, StartupDisabledData),
                NeedsAdmin = regHive == RegHive.LocalMachine,
                Description = $"Turn off the startup entry \"{change.DisplayName}\"",
            });
    }

    private static UndoProposal Toggle(Change change, string noun, Func<Change, UndoStep> disable)
    {
        var enabledNow = change.Current.Get(Props.Enabled);
        switch (change.Kind)
        {
            case ChangeKind.Added when enabledNow == PropValues.False:
                return Nothing(change, $"The {noun} is already turned off.");
            case ChangeKind.Added:
                return Available(change, $"Turn the {noun} off. It stays in place, so it can be turned back on.", disable(change));
            case ChangeKind.Modified when change.PropertyChanges.Any(p =>
                p.Name.Equals(Props.Enabled, StringComparison.OrdinalIgnoreCase) && p.Before == PropValues.False && p.After == PropValues.True):
                return Available(change, $"Turn the {noun} back off, as it was before.", disable(change));
            case ChangeKind.Modified:
                return Report(change, $"Only turning a {noun} off is offered here.");
            default:
                return Report(change, $"A {noun} was removed. Reinstall the program that had it if you still need it.");
        }
    }

    private static UndoProposal Shell(Change change)
    {
        var item = change.Current;
        if (change.Kind == ChangeKind.Removed)
        {
            return Report(change, "A shell extension was removed. Reinstall the program that had it if you still need it.");
        }

        if (change.Kind == ChangeKind.Modified && !change.PropertyChanges.Any(p =>
                (p.Name.Equals(Props.Enabled, StringComparison.OrdinalIgnoreCase) && p.After == PropValues.True)
                || (p.Name.Equals(Props.Blocked, StringComparison.OrdinalIgnoreCase) && p.After is null)))
        {
            return Report(change, "Only blocking or hiding a shell extension is offered here.");
        }

        if (item.Get(Props.ShellKind) == PropValues.ShellVerb)
        {
            var hive = item.Get(Props.VerbHive);
            var path = item.Get(Props.VerbPath);
            if (hive is null || path is null)
            {
                return Report(change, "There's no safe way to hide this right-click command here.");
            }

            if (item.Get(Props.Enabled) == PropValues.False)
            {
                return Nothing(change, "This right-click command is already hidden.");
            }

            var regHive = RegHives.Parse(hive);
            return Available(change,
                "Hide this right-click command by adding Windows' \"LegacyDisable\" marker. Nothing is deleted.",
                new UndoStep
                {
                    Kind = UndoStepKind.SetRegistryValue,
                    Value = new RegValueRef(regHive, path, "LegacyDisable", RegView.Registry64),
                    Data = new RegData(RegKind.String, ""),
                    NeedsAdmin = regHive == RegHive.LocalMachine,
                    Description = $"Hide the right-click command \"{change.DisplayName}\"",
                });
        }

        var clsid = item.Get(Props.Clsid);
        if (clsid is null || !Guid.TryParse(clsid, out var guid))
        {
            return Report(change, "This extension has no class id, so it can't be blocked here.");
        }

        if (item.Get(Props.Blocked) == PropValues.True)
        {
            return Nothing(change, "This extension is already on Windows' blocked list.");
        }

        var name = item.Get("Name") ?? change.DisplayName;
        return Available(change,
            "Add it to Windows' own list of blocked shell extensions so Explorer stops loading it. Restart Explorer or sign out for it to take effect.",
            new UndoStep
            {
                Kind = UndoStepKind.SetRegistryValue,
                Value = new RegValueRef(RegHive.LocalMachine, ShellBlockedKey, guid.ToString("B").ToUpperInvariant(), RegView.Registry64),
                Data = new RegData(RegKind.String, name),
                NeedsAdmin = true,
                Description = $"Block the shell extension \"{name}\"",
            });
    }

    private static UndoProposal Environment(Change change)
    {
        var item = change.Current;
        var hive = item.Get(Props.Hive);
        var path = item.Get(Props.RegistryPath);
        var valueName = item.Get(Props.ValueName);
        if (hive is null || path is null || valueName is null)
        {
            return Report(change, "There's not enough information to change this back safely.");
        }

        var regHive = RegHives.Parse(hive);
        var reference = new RegValueRef(regHive, path, valueName, RegView.Registry64);
        var admin = regHive == RegHive.LocalMachine;
        var scope = regHive == RegHive.LocalMachine ? "system" : "your";

        if (item.Get(Props.EnvKind) == PropValues.EnvPathEntry)
        {
            var entry = item.Get(Props.PathEntry) ?? change.DisplayName;
            return change.Kind == ChangeKind.Added
                ? Available(change, $"Remove this folder from {scope} PATH. The other PATH entries stay as they are.", new UndoStep
                {
                    Kind = UndoStepKind.RemovePathEntry,
                    Value = reference,
                    Text = entry,
                    NeedsAdmin = admin,
                    TouchesEnvironment = true,
                    Description = $"Remove \"{entry}\" from {scope} PATH",
                })
                : Report(change, "A folder was removed from PATH. Add it back in System Properties > Environment Variables if you need it.");
        }

        return change.Kind switch
        {
            ChangeKind.Added => Available(change, $"Delete the variable {valueName} that was added.", new UndoStep
            {
                Kind = UndoStepKind.DeleteRegistryValue,
                Value = reference,
                NeedsAdmin = admin,
                TouchesEnvironment = true,
                Description = $"Delete the {scope} environment variable {valueName}",
            }),
            _ => Available(change, $"Set {valueName} back to its old value.", new UndoStep
            {
                Kind = UndoStepKind.SetRegistryValue,
                Value = reference,
                Data = new RegData(RegHives.ParseKind(change.Before!.Get(Props.ValueKind)), change.Before.Get(Props.Value) ?? ""),
                NeedsAdmin = admin,
                TouchesEnvironment = true,
                Description = $"Set the {scope} environment variable {valueName} back to \"{change.Before.Get(Props.Value)}\"",
            }),
        };
    }

    private static UndoProposal Available(Change change, string explanation, UndoStep step) =>
        new() { Change = change, Availability = UndoAvailability.Available, Explanation = explanation, Steps = [step] };

    private static UndoProposal Nothing(Change change, string explanation) =>
        new() { Change = change, Availability = UndoAvailability.NothingToDo, Explanation = explanation };

    private static UndoProposal Report(Change change, string explanation) =>
        new() { Change = change, Availability = UndoAvailability.ReportOnly, Explanation = explanation };
}

using InstallChangeTracker.Core.Diffing;
using InstallChangeTracker.Core.Model;

namespace InstallChangeTracker.Core.Reports;

/// <summary>Plain-text descriptions of changes, shared by the window and the reports.</summary>
public static class ChangeText
{
    /// <summary>Properties that only exist for the undo planner; not worth showing.</summary>
    private static readonly HashSet<string> Internal = new(StringComparer.OrdinalIgnoreCase)
    {
        Props.ApprovedHive, Props.ApprovedPath, Props.ApprovedValueName, Props.StartupKind, Props.ShellKind,
        Props.EnvKind, Props.VerbHive, Props.VerbPath, Props.Hive, Props.RegistryPath, Props.ValueName,
        Props.ValueKind, Props.PathEntry, Props.RuleId, Props.TaskPath, Props.ServiceName,
    };

    public static string Kind(ChangeKind kind) => kind switch
    {
        ChangeKind.Added => "Added",
        ChangeKind.Removed => "Removed",
        _ => "Changed",
    };

    /// <summary>The properties worth showing for an added or removed item, or what changed for a changed one.</summary>
    public static IReadOnlyList<(string Name, string Value)> Details(Change change)
    {
        if (change.Kind == ChangeKind.Modified)
        {
            return change.PropertyChanges
                .Where(p => !Internal.Contains(p.Name))
                .Select(p => (Label(p.Name), $"{Show(p.Before)} → {Show(p.After)}"))
                .ToList();
        }

        return change.Current.Properties
            .Where(p => !Internal.Contains(p.Key) && p.Value.Length > 0)
            .OrderBy(p => Rank(p.Key)).ThenBy(p => p.Key, StringComparer.OrdinalIgnoreCase)
            .Select(p => (Label(p.Key), p.Value))
            .ToList();
    }

    public static string DetailsLine(Change change) =>
        string.Join("; ", Details(change).Select(d => $"{d.Name}: {d.Value}"));

    /// <summary>Formats a time the way the user likes it: yyyy-mm-dd and 24-hour clock, in the given zone.</summary>
    public static string Time(DateTimeOffset at, TimeZoneInfo zone) =>
        TimeZoneInfo.ConvertTime(at, zone).ToString("yyyy-MM-dd HH:mm");

    private static string Show(string? value) => value is null ? "(none)" : value.Length == 0 ? "(empty)" : value;

    private static string Label(string name) => name switch
    {
        Props.StartType => "Start type",
        Props.ImagePath => "Program",
        Props.UninstallString => "Uninstall command",
        Props.InstallLocation => "Install folder",
        Props.Clsid => "Class id",
        _ => name,
    };

    private static int Rank(string name) => name switch
    {
        Props.Location => 0,
        Props.Version or Props.StartType or Props.Enabled => 1,
        Props.Publisher or Props.Command or Props.ImagePath or Props.Path => 2,
        _ => 3,
    };
}

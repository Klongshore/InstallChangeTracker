namespace InstallChangeTracker.Core.Model;

/// <summary>
/// One recorded thing, such as a service or a Run key value. <see cref="Key"/> identifies it within its
/// category across snapshots; <see cref="Properties"/> holds what is compared. Well-known property names
/// used by the undo planner are in <see cref="Props"/>.
/// </summary>
public sealed class SnapshotItem
{
    public required ItemCategory Category { get; init; }
    public required string Key { get; init; }
    public required string DisplayName { get; init; }
    private readonly Dictionary<string, string> _properties = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Property names are case-insensitive, also after loading from JSON.</summary>
    public Dictionary<string, string> Properties
    {
        get => _properties;
        init => _properties = new Dictionary<string, string>(value, StringComparer.OrdinalIgnoreCase);
    }

    public string? Get(string name) => Properties.TryGetValue(name, out var v) ? v : null;
}

/// <summary>Property names shared by collectors and the undo planner.</summary>
public static class Props
{
    // Common
    public const string Location = "Location";
    public const string Path = "Path";
    public const string Command = "Command";
    public const string Enabled = "Enabled";
    public const string Publisher = "Publisher";
    public const string Version = "Version";

    // Services
    public const string ServiceName = "ServiceName";
    public const string StartType = "StartType";
    public const string ImagePath = "ImagePath";
    public const string Account = "Account";

    // Startup entries: the Task Manager "StartupApproved" value that enables or disables the entry.
    public const string StartupKind = "StartupKind";
    public const string ApprovedHive = "ApprovedHive";
    public const string ApprovedPath = "ApprovedPath";
    public const string ApprovedValueName = "ApprovedValueName";

    // Scheduled tasks
    public const string TaskPath = "TaskPath";

    // Shell extensions
    public const string ShellKind = "ShellKind";
    public const string Clsid = "Clsid";
    public const string VerbHive = "VerbHive";
    public const string VerbPath = "VerbPath";
    public const string Blocked = "Blocked";

    // Environment variables
    public const string Scope = "Scope";
    public const string Hive = "Hive";
    public const string RegistryPath = "RegistryPath";
    public const string ValueName = "ValueName";
    public const string Value = "Value";
    public const string ValueKind = "ValueKind";
    public const string PathEntry = "PathEntry";
    /// <summary>PropValues.EnvVariable or PropValues.EnvPathEntry.</summary>
    public const string EnvKind = "EnvKind";

    // Firewall
    public const string RuleId = "RuleId";

    // Installed programs
    public const string UninstallString = "UninstallString";
    public const string InstallLocation = "InstallLocation";
}

/// <summary>Values used in <see cref="Props"/> fields.</summary>
public static class PropValues
{
    public const string True = "True";
    public const string False = "False";

    public const string StartupRunKey = "RunKey";
    public const string StartupRunOnce = "RunOnce";
    public const string StartupFolder = "StartupFolder";
    public const string StartupPolicy = "Policy";
    public const string StartupWinlogon = "Winlogon";

    public const string ShellHandler = "Handler";
    public const string ShellVerb = "Verb";
    public const string ShellApproved = "Approved";
    public const string ShellOverlay = "IconOverlay";

    public const string EnvVariable = "Variable";
    public const string EnvPathEntry = "PathEntry";
}

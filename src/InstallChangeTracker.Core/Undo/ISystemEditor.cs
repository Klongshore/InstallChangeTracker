using InstallChangeTracker.Core.Model;

namespace InstallChangeTracker.Core.Undo;

/// <summary>
/// The only way undo touches the system. Each method does one small, reversible thing.
/// The Windows implementation is in the app; tests use a mock.
/// </summary>
public interface ISystemEditor
{
    bool IsElevated { get; }

    /// <summary>Returns null when the value doesn't exist.</summary>
    RegData? ReadValue(RegValueRef value);
    void WriteValue(RegValueRef value, RegData data);
    /// <summary>Does nothing when the value doesn't exist.</summary>
    void DeleteValue(RegValueRef value);

    /// <summary>Returns <see cref="ServiceStartType.Unknown"/> when the service doesn't exist.</summary>
    ServiceStartType GetServiceStartType(string serviceName);
    void SetServiceStartType(string serviceName, ServiceStartType startType);

    /// <summary>Returns null when the task doesn't exist.</summary>
    bool? GetTaskEnabled(string taskPath);
    void SetTaskEnabled(string taskPath, bool enabled);

    /// <summary>Returns null when the rule doesn't exist. <paramref name="ruleId"/> is the rule's unique name (its registry value name).</summary>
    bool? GetFirewallRuleEnabled(string ruleId);
    void SetFirewallRuleEnabled(string ruleId, bool enabled);

    /// <summary>Tells running programs that environment variables changed.</summary>
    void BroadcastEnvironmentChange();

    RestorePointResult CreateRestorePoint(string description);

    /// <summary>Saves a .reg backup of a whole key, its subkeys included.</summary>
    void ExportRegistryKey(RegHive hive, string keyPath, RegView view, string filePath);

    /// <summary>Saves a scheduled task's XML definition.</summary>
    void ExportTask(string taskPath, string filePath);
}

public sealed record RestorePointResult(bool Created, string Message);

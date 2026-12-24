using InstallChangeTracker.Core.Model;

namespace InstallChangeTracker.Core.Undo;

public enum UndoStepKind
{
    /// <summary>Set a registry value. Uses <see cref="UndoStep.Value"/> and <see cref="UndoStep.Data"/>.</summary>
    SetRegistryValue,
    /// <summary>Delete a registry value. Uses <see cref="UndoStep.Value"/>.</summary>
    DeleteRegistryValue,
    /// <summary>Remove one entry from a PATH-style value. Uses <see cref="UndoStep.Value"/> and <see cref="UndoStep.Text"/>.</summary>
    RemovePathEntry,
    /// <summary>Uses <see cref="UndoStep.Target"/> (service name) and <see cref="UndoStep.StartType"/>.</summary>
    SetServiceStartType,
    /// <summary>Uses <see cref="UndoStep.Target"/> (task path) and <see cref="UndoStep.Enable"/>.</summary>
    SetTaskEnabled,
    /// <summary>Uses <see cref="UndoStep.Target"/> (rule id) and <see cref="UndoStep.Enable"/>.</summary>
    SetFirewallRuleEnabled,
}

/// <summary>One small change to the system, with a plain description of what it does.</summary>
public sealed record UndoStep
{
    public required UndoStepKind Kind { get; init; }
    public required string Description { get; init; }
    public bool NeedsAdmin { get; init; }

    public RegValueRef? Value { get; init; }
    public RegData? Data { get; init; }
    public string? Target { get; init; }
    public string? Text { get; init; }
    public ServiceStartType? StartType { get; init; }
    public bool? Enable { get; init; }

    /// <summary>True when this step changes an environment variable, so programs need to be told.</summary>
    public bool TouchesEnvironment { get; init; }

    /// <summary>What identifies the thing this step changes, so two proposals don't change it twice.</summary>
    public string TargetKey => Kind switch
    {
        UndoStepKind.SetRegistryValue or UndoStepKind.DeleteRegistryValue => "reg:" + Value,
        UndoStepKind.RemovePathEntry => "path:" + Value + "|" + Text,
        UndoStepKind.SetServiceStartType => "svc:" + Target,
        UndoStepKind.SetTaskEnabled => "task:" + Target,
        UndoStepKind.SetFirewallRuleEnabled => "fw:" + Target,
        _ => Kind + ":" + Target,
    };
}

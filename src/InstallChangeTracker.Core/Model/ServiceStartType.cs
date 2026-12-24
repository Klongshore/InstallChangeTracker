namespace InstallChangeTracker.Core.Model;

public enum ServiceStartType { Boot, System, Automatic, AutomaticDelayed, Manual, Disabled, Unknown }

public static class ServiceStartTypes
{
    /// <summary>Maps the Services registry "Start" value plus "DelayedAutostart".</summary>
    public static ServiceStartType FromRegistry(int start, bool delayed) => start switch
    {
        0 => ServiceStartType.Boot,
        1 => ServiceStartType.System,
        2 => delayed ? ServiceStartType.AutomaticDelayed : ServiceStartType.Automatic,
        3 => ServiceStartType.Manual,
        4 => ServiceStartType.Disabled,
        _ => ServiceStartType.Unknown,
    };

    public static ServiceStartType Parse(string? text) =>
        Enum.TryParse<ServiceStartType>(text, ignoreCase: true, out var t) ? t : ServiceStartType.Unknown;

    public static string Describe(ServiceStartType type) => type switch
    {
        ServiceStartType.AutomaticDelayed => "Automatic (delayed start)",
        _ => type.ToString(),
    };
}

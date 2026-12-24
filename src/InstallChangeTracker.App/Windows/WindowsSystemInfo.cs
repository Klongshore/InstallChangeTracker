using System.Security.Principal;
using InstallChangeTracker.Core.Snapshots;

namespace InstallChangeTracker.App.Windows;

/// <summary>Machine, user and elevation facts for the current Windows session.</summary>
public sealed class WindowsSystemInfo : ISystemInfo
{
    public string MachineName => Environment.MachineName;

    public string UserName => Environment.UserName;

    public bool IsElevated => CurrentProcessIsElevated();

    /// <summary>True when this process runs with an administrator token (not just as a member of Administrators).</summary>
    internal static bool CurrentProcessIsElevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
    }
}

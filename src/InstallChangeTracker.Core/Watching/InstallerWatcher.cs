namespace InstallChangeTracker.Core.Watching;

/// <summary>A running process, as the watcher needs it.</summary>
public sealed record ProcessInfo(int Id, string Name, int SessionId);

public enum WatchEventKind { InstallerStarted, InstallFinished }

public sealed record WatchEvent(WatchEventKind Kind, IReadOnlyList<string> InstallerNames);

/// <summary>
/// Spots installers starting and finishing from a list of running processes, polled every few seconds.
/// An install counts as finished once no installer has run for <see cref="SettleTime"/>, so chained installers
/// (a setup that runs a redistributable, then an MSI) count as one install.
/// </summary>
public sealed class InstallerWatcher(TimeProvider time, TimeSpan settleTime, IEnumerable<string>? extraNames = null, int ownProcessId = -1)
{
    private static readonly string[] NameParts = ["setup", "install", "unins"];

    /// <summary>Windows' own background processes whose names look like installers.</summary>
    private static readonly HashSet<string> NotInstallers = new(StringComparer.OrdinalIgnoreCase)
    {
        "TrustedInstaller", "InstallAgent", "InstallAgentUserBroker", "SetupHost", "InstallChangeTracker",
        "MicrosoftEdgeUpdate", "OfficeClickToRun", "WindowsUpdateBox", "UsoClient", "SecurityHealthSetup",
    };

    private readonly HashSet<string> _extra = new(extraNames ?? [], StringComparer.OrdinalIgnoreCase);
    private readonly HashSet<string> _seenNames = new(StringComparer.OrdinalIgnoreCase);
    private bool _running;
    private DateTimeOffset? _quietSince;

    public TimeSpan SettleTime { get; } = settleTime;

    public bool IsInstallRunning => _running;

    public bool IsInstaller(ProcessInfo process)
    {
        if (process.Id == ownProcessId || process.SessionId == 0 || NotInstallers.Contains(process.Name))
        {
            // Session 0 holds services, including the Windows Installer service, which lingers after installs.
            return false;
        }

        if (_extra.Contains(process.Name) || process.Name.Equals("msiexec", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        return NameParts.Any(part => process.Name.Contains(part, StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>Feeds one poll of the running processes; returns an event when an install starts or finishes.</summary>
    public WatchEvent? Observe(IEnumerable<ProcessInfo> processes)
    {
        var installers = processes.Where(IsInstaller).Select(p => p.Name).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        var now = time.GetUtcNow();

        if (installers.Count > 0)
        {
            _quietSince = null;
            var isNew = !_running;
            _running = true;
            foreach (var name in installers)
            {
                _seenNames.Add(name);
            }

            return isNew ? new WatchEvent(WatchEventKind.InstallerStarted, installers) : null;
        }

        if (!_running)
        {
            return null;
        }

        _quietSince ??= now;
        if (now - _quietSince < SettleTime)
        {
            return null;
        }

        _running = false;
        _quietSince = null;
        var names = _seenNames.Order(StringComparer.OrdinalIgnoreCase).ToList();
        _seenNames.Clear();
        return new WatchEvent(WatchEventKind.InstallFinished, names);
    }
}

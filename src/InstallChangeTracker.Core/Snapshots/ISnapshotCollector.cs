using InstallChangeTracker.Core.Model;

namespace InstallChangeTracker.Core.Snapshots;

/// <summary>Reads one category of the system. Windows implementations live in the app.</summary>
public interface ISnapshotCollector
{
    ItemCategory Category { get; }

    /// <summary>Adds items to <paramref name="sink"/>; reports unreadable parts as problems instead of throwing.</summary>
    void Collect(ICollectorSink sink, CancellationToken cancellationToken);
}

public interface ICollectorSink
{
    void Add(SnapshotItem item);
    void Problem(string message, bool needsAdmin = false);
}

/// <summary>Facts about the machine and user at snapshot time.</summary>
public interface ISystemInfo
{
    string MachineName { get; }
    string UserName { get; }
    bool IsElevated { get; }
}

using InstallChangeTracker.Core.Model;

namespace InstallChangeTracker.Core.Snapshots;

/// <summary>Runs every collector and builds a <see cref="Snapshot"/>. One failing collector never stops the others.</summary>
public sealed class SnapshotTaker(IEnumerable<ISnapshotCollector> collectors, ISystemInfo systemInfo, TimeProvider time)
{
    private readonly IReadOnlyList<ISnapshotCollector> _collectors = collectors.ToList();

    public Snapshot Take(string label, IProgress<ItemCategory>? progress = null, CancellationToken cancellationToken = default)
    {
        var now = time.GetLocalNow();
        var snapshot = new Snapshot
        {
            Id = now.ToString("yyyyMMdd-HHmmss") + "-" + Guid.NewGuid().ToString("N")[..6],
            Label = label,
            TakenAt = now,
            MachineName = systemInfo.MachineName,
            UserName = systemInfo.UserName,
            WasElevated = systemInfo.IsElevated,
        };

        foreach (var collector in _collectors)
        {
            cancellationToken.ThrowIfCancellationRequested();
            progress?.Report(collector.Category);
            var sink = new Sink(snapshot, collector.Category);
            try
            {
                collector.Collect(sink, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                sink.Problem($"Couldn't read this part: {ex.Message}");
            }

            if (!snapshot.Categories.Contains(collector.Category))
            {
                snapshot.Categories.Add(collector.Category);
            }
        }

        return snapshot;
    }

    private sealed class Sink(Snapshot snapshot, ItemCategory category) : ICollectorSink
    {
        private readonly HashSet<string> _keys = new(
            snapshot.Items.Where(i => i.Category == category).Select(i => i.Key), StringComparer.OrdinalIgnoreCase);

        public void Add(SnapshotItem item)
        {
            if (item.Category != category)
            {
                throw new InvalidOperationException($"A {category} collector added a {item.Category} item.");
            }

            // Keys are compared case-insensitively, like Windows paths and registry names.
            if (_keys.Add(item.Key))
            {
                snapshot.Items.Add(item);
            }
        }

        public void Problem(string message, bool needsAdmin = false) =>
            snapshot.Problems.Add(new CollectorProblem(category, message, needsAdmin));
    }
}

using InstallChangeTracker.Core.Model;
using InstallChangeTracker.Core.Snapshots;

namespace InstallChangeTracker.App.Windows;

/// <summary>Scheduled tasks, hidden ones included, read through the Task Scheduler COM API.</summary>
public sealed class ScheduledTaskCollector : ISnapshotCollector
{
    // TASK_ENUM_HIDDEN
    private const int IncludeHidden = 1;

    public ItemCategory Category => ItemCategory.ScheduledTask;

    public void Collect(ICollectorSink sink, CancellationToken cancellationToken)
    {
        dynamic root;
        try
        {
            root = TaskSchedulerCom.Connect().GetFolder(@"\");
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Problems.Report(sink, "the Task Scheduler", ex);
            return;
        }

        CollectFolder(root, sink, cancellationToken);
    }

    private void CollectFolder(dynamic folder, ICollectorSink sink, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        string folderPath = TryGet(() => (string?)folder.Path) ?? "?";

        try
        {
            dynamic tasks = folder.GetTasks(IncludeHidden);
            int count = tasks.Count;
            // COM collections are 1-based.
            for (var i = 1; i <= count; i++)
            {
                cancellationToken.ThrowIfCancellationRequested();
                AddTask(tasks.Item(i), sink);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Problems.Report(sink, $"the tasks in folder {folderPath}", ex);
        }

        dynamic subfolders;
        int subfolderCount;
        try
        {
            subfolders = folder.GetFolders(0);
            subfolderCount = subfolders.Count;
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Problems.Report(sink, $"the subfolders of task folder {folderPath}", ex);
            return;
        }

        for (var i = 1; i <= subfolderCount; i++)
        {
            dynamic? subfolder = null;
            try
            {
                subfolder = subfolders.Item(i);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Problems.Report(sink, $"a subfolder of task folder {folderPath}", ex);
            }

            if (subfolder is not null)
            {
                CollectFolder(subfolder, sink, cancellationToken);
            }
        }
    }

    private void AddTask(dynamic task, ICollectorSink sink)
    {
        string? path = TryGet(() => (string?)task.Path);
        if (string.IsNullOrEmpty(path))
        {
            return;
        }

        string name = TryGet(() => (string?)task.Name) ?? path;
        bool? enabled = TryGet(() => (bool?)(bool)task.Enabled);
        dynamic? definition = TryGet(() => (object?)task.Definition);

        var item = Items.New(Category, path, name)
            .Set(Props.TaskPath, path)
            .Set(Props.Enabled, enabled is { } e ? Items.Bool(e) : null);
        if (definition is not null)
        {
            item.Set("Author", TryGet(() => (string?)definition.RegistrationInfo.Author))
                .Set("Run As", TryGet(() => (string?)definition.Principal.UserId))
                .Set("Actions", TryGet(() => (string?)DescribeActions(definition.Actions)))
                .Set("Triggers", TryGet(() => (string?)DescribeTriggers(definition.Triggers)));
        }

        sink.Add(item);
    }

    private static string DescribeActions(dynamic actions)
    {
        var parts = new List<string>();
        int count = actions.Count;
        for (var i = 1; i <= count; i++)
        {
            dynamic action = actions.Item(i);
            int type = action.Type;
            parts.Add(type switch
            {
                0 => $"{(string?)action.Path} {(string?)action.Arguments}".Trim(),
                5 => $"(COM handler {(string?)action.ClassId})",
                6 => "(Send e-mail)",
                7 => "(Show message)",
                _ => $"(Action type {type})",
            });
        }

        return string.Join(" ; ", parts);
    }

    private static string DescribeTriggers(dynamic triggers)
    {
        var parts = new List<string>();
        int count = triggers.Count;
        for (var i = 1; i <= count; i++)
        {
            int type = triggers.Item(i).Type;
            parts.Add(type switch
            {
                0 => "Event",
                1 => "Time",
                2 => "Daily",
                3 => "Weekly",
                4 => "Monthly",
                5 => "MonthlyDOW",
                6 => "Idle",
                7 => "Registration",
                8 => "Boot",
                9 => "Logon",
                11 => "SessionStateChange",
                _ => $"Type {type}",
            });
        }

        return string.Join(", ", parts);
    }

    /// <summary>Reads one COM property; a task with a damaged definition shouldn't lose the whole item.</summary>
    private static T? TryGet<T>(Func<T?> read)
    {
        try
        {
            return read();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return default;
        }
    }
}

/// <summary>Creates a connected Task Scheduler service object (shared by the collector and the editor).</summary>
internal static class TaskSchedulerCom
{
    public static dynamic Connect()
    {
        var type = Type.GetTypeFromProgID("Schedule.Service")
            ?? throw new InvalidOperationException("The Task Scheduler service object isn't registered.");
        dynamic service = Activator.CreateInstance(type)
            ?? throw new InvalidOperationException("Couldn't create the Task Scheduler service object.");
        service.Connect();
        return service;
    }
}

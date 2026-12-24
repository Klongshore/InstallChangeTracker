using System.Text.Json;
using System.Text.Json.Serialization;
using InstallChangeTracker.Core.Diffing;
using InstallChangeTracker.Core.Model;
using InstallChangeTracker.Core.Undo;

namespace InstallChangeTracker.Core.Storage;

/// <summary>A snapshot's details without its items, for listing.</summary>
public sealed record SnapshotSummary(string Id, string Label, DateTimeOffset TakenAt, bool WasElevated, int ItemCount, int ProblemCount);

public sealed class AppSettings
{
    public List<IgnoreRule> IgnoreRules { get; set; } = [];
    public ServiceStartType NewServiceStartType { get; set; } = ServiceStartType.Manual;
    public bool CreateRestorePoint { get; set; } = true;

    /// <summary>Extra process names (without .exe) the watcher treats as installers.</summary>
    public List<string> ExtraInstallerNames { get; set; } = [];
}

/// <summary>
/// Keeps snapshots, undo journals and settings as JSON files under one folder
/// (on Windows: %LOCALAPPDATA%\InstallChangeTracker). Writes go to a temporary file first, so a crash
/// never leaves half a file.
/// </summary>
public sealed class JsonStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        WriteIndented = false,
        Converters = { new JsonStringEnumConverter() },
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
    };

    private static readonly JsonSerializerOptions JsonIndented = new(Json) { WriteIndented = true };

    private readonly object _indexLock = new();

    public JsonStore(string root)
    {
        Root = root;
        Directory.CreateDirectory(SnapshotsFolder);
        Directory.CreateDirectory(UndoFolder);
    }

    public string Root { get; }
    public string SnapshotsFolder => Path.Combine(Root, "snapshots");
    public string UndoFolder => Path.Combine(Root, "undo");
    private string IndexFile => Path.Combine(SnapshotsFolder, "index.json");
    private string SettingsFile => Path.Combine(Root, "settings.json");

    public void SaveSnapshot(Snapshot snapshot)
    {
        WriteAtomic(SnapshotFile(snapshot.Id), JsonSerializer.Serialize(snapshot, Json));
        UpdateIndex(list =>
        {
            list.RemoveAll(s => s.Id == snapshot.Id);
            list.Add(Summarize(snapshot));
        });
    }

    public Snapshot LoadSnapshot(string id) =>
        JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(SnapshotFile(id)), Json)
        ?? throw new InvalidDataException($"Snapshot {id} is empty.");

    /// <summary>Newest first. Rebuilds the index from the files if it's missing or damaged.</summary>
    public IReadOnlyList<SnapshotSummary> ListSnapshots()
    {
        lock (_indexLock)
        {
            var list = ReadIndex() ?? RebuildIndex();
            return list.OrderByDescending(s => s.TakenAt).ToList();
        }
    }

    public void RenameSnapshot(string id, string label)
    {
        var snapshot = LoadSnapshot(id);
        snapshot.Label = label;
        SaveSnapshot(snapshot);
    }

    public void DeleteSnapshot(string id)
    {
        File.Delete(SnapshotFile(id));
        UpdateIndex(list => list.RemoveAll(s => s.Id == id));
    }

    /// <summary>Makes a new, empty folder for one undo run's backups.</summary>
    public string NewBackupFolder(DateTimeOffset now)
    {
        var name = now.ToString("yyyy-MM-dd_HHmmss");
        var folder = Path.Combine(UndoFolder, name);
        for (var n = 2; Directory.Exists(folder); n++)
        {
            folder = Path.Combine(UndoFolder, $"{name}_{n}");
        }

        Directory.CreateDirectory(folder);
        return folder;
    }

    public void SaveJournal(UndoJournal journal) =>
        WriteAtomic(Path.Combine(UndoFolder, $"journal-{journal.Id}.json"), JsonSerializer.Serialize(journal, JsonIndented));

    /// <summary>Newest first; unreadable journals are skipped.</summary>
    public IReadOnlyList<UndoJournal> ListJournals()
    {
        var journals = new List<UndoJournal>();
        foreach (var file in Directory.EnumerateFiles(UndoFolder, "journal-*.json"))
        {
            try
            {
                if (JsonSerializer.Deserialize<UndoJournal>(File.ReadAllText(file), Json) is { } journal)
                {
                    journals.Add(journal);
                }
            }
            catch (JsonException)
            {
            }
        }

        return journals.OrderByDescending(j => j.RanAt).ToList();
    }

    public AppSettings LoadSettings()
    {
        try
        {
            return File.Exists(SettingsFile)
                ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(SettingsFile), Json) ?? new AppSettings()
                : new AppSettings();
        }
        catch (JsonException)
        {
            return new AppSettings();
        }
    }

    public void SaveSettings(AppSettings settings) => WriteAtomic(SettingsFile, JsonSerializer.Serialize(settings, JsonIndented));

    private string SnapshotFile(string id)
    {
        if (id.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0 || id.Contains(".."))
        {
            throw new ArgumentException("Not a valid snapshot id.", nameof(id));
        }

        return Path.Combine(SnapshotsFolder, id + ".json");
    }

    private static SnapshotSummary Summarize(Snapshot s) => new(s.Id, s.Label, s.TakenAt, s.WasElevated, s.Items.Count, s.Problems.Count);

    private void UpdateIndex(Action<List<SnapshotSummary>> change)
    {
        lock (_indexLock)
        {
            var list = ReadIndex() ?? RebuildIndex();
            change(list);
            WriteAtomic(IndexFile, JsonSerializer.Serialize(list, JsonIndented));
        }
    }

    private List<SnapshotSummary>? ReadIndex()
    {
        try
        {
            return File.Exists(IndexFile) ? JsonSerializer.Deserialize<List<SnapshotSummary>>(File.ReadAllText(IndexFile), Json) : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private List<SnapshotSummary> RebuildIndex()
    {
        var list = new List<SnapshotSummary>();
        foreach (var file in Directory.EnumerateFiles(SnapshotsFolder, "*.json"))
        {
            if (Path.GetFileName(file).Equals("index.json", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            try
            {
                if (JsonSerializer.Deserialize<Snapshot>(File.ReadAllText(file), Json) is { } s)
                {
                    list.Add(Summarize(s));
                }
            }
            catch (JsonException)
            {
            }
        }

        WriteAtomic(IndexFile, JsonSerializer.Serialize(list, JsonIndented));
        return list;
    }

    private static void WriteAtomic(string path, string content)
    {
        var temp = path + ".tmp";
        File.WriteAllText(temp, content);
        File.Move(temp, path, overwrite: true);
    }
}

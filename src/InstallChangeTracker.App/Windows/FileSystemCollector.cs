using InstallChangeTracker.Core.Model;
using InstallChangeTracker.Core.Snapshots;

namespace InstallChangeTracker.App.Windows;

/// <summary>
/// Folders (and a few kinds of files) in the places installers write to. Records names only, never contents or
/// sizes, and doesn't follow junctions or symbolic links.
/// </summary>
public sealed class FileSystemCollector : ISnapshotCollector
{
    /// <summary>What gets recorded under a root.</summary>
    private enum Mode
    {
        /// <summary>Folders only.</summary>
        Folders,
        /// <summary>Folders and every file.</summary>
        FoldersAndFiles,
        /// <summary>Only files whose extension is in the root's list, directly in the root.</summary>
        FilesOnly,
    }

    private sealed record Root(string Path, string Token, string FriendlyName, int Depth, Mode Mode,
        bool SkipNoisyFolders = false, string[]? Extensions = null);

    /// <summary>Folders under AppData/ProgramData that are recorded but not looked into: they're huge or churn constantly.</summary>
    private static readonly HashSet<string> NoisyFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft", "Packages", "Temp", "Windows", "Microsoft Office", "WindowsApps", "User Data", "Mozilla",
        "NVIDIA Corporation", "CrashDumps", "D3DSCache",
    };

    // Children are enumerated without following reparse points; inaccessible subfolders are skipped silently.
    private static readonly EnumerationOptions ChildOptions = new()
    {
        IgnoreInaccessible = true,
        RecurseSubdirectories = false,
        AttributesToSkip = FileAttributes.ReparsePoint,
    };

    // The root itself is opened without IgnoreInaccessible so that a root we can't read is reported.
    private static readonly EnumerationOptions RootOptions = new()
    {
        IgnoreInaccessible = false,
        RecurseSubdirectories = false,
        AttributesToSkip = FileAttributes.ReparsePoint,
    };

    public ItemCategory Category => ItemCategory.FileSystem;

    public void Collect(ICollectorSink sink, CancellationToken cancellationToken)
    {
        foreach (var root in Roots())
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (!Directory.Exists(root.Path))
            {
                continue;
            }

            try
            {
                Walk(root, root.Path, 1, isRoot: true, sink, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                Problems.Report(sink, $"{root.FriendlyName} ({root.Path})", ex);
            }
        }
    }

    private static IEnumerable<Root> Roots()
    {
        static string Folder(Environment.SpecialFolder f) => Environment.GetFolderPath(f);

        var programFiles = Folder(Environment.SpecialFolder.ProgramFiles);
        var programFilesX86 = Folder(Environment.SpecialFolder.ProgramFilesX86);
        var roots = new List<Root>
        {
            new(programFiles, "%ProgramFiles%", "Program Files", 2, Mode.Folders),
        };
        if (!string.IsNullOrEmpty(programFilesX86) && !SamePath(programFiles, programFilesX86))
        {
            roots.Add(new(programFilesX86, "%ProgramFiles(x86)%", "Program Files (x86)", 2, Mode.Folders));
        }

        roots.AddRange(
        [
            new(Folder(Environment.SpecialFolder.CommonApplicationData), "%ProgramData%", "ProgramData", 2, Mode.Folders, SkipNoisyFolders: true),
            new(Folder(Environment.SpecialFolder.ApplicationData), "%AppData%", "AppData (Roaming)", 2, Mode.Folders, SkipNoisyFolders: true),
            new(Folder(Environment.SpecialFolder.LocalApplicationData), "%LocalAppData%", "AppData (Local)", 2, Mode.Folders, SkipNoisyFolders: true),
            new(Folder(Environment.SpecialFolder.CommonPrograms), "%CommonStartMenu%", "Start menu (all users)", 3, Mode.FoldersAndFiles),
            new(Folder(Environment.SpecialFolder.Programs), "%StartMenu%", "Start menu (current user)", 3, Mode.FoldersAndFiles),
            new(Folder(Environment.SpecialFolder.CommonDesktopDirectory), "%PublicDesktop%", "Public desktop", 1, Mode.FilesOnly, Extensions: [".lnk", ".url"]),
            new(Folder(Environment.SpecialFolder.DesktopDirectory), "%Desktop%", "Desktop", 1, Mode.FilesOnly, Extensions: [".lnk", ".url"]),
            new(Path.Combine(Environment.SystemDirectory, "drivers"), "%Drivers%", "Drivers folder", 1, Mode.FilesOnly, Extensions: [".sys"]),
        ]);

        return roots.Where(r => !string.IsNullOrEmpty(r.Path));
    }

    private void Walk(Root root, string folder, int depth, bool isRoot, ICollectorSink sink, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        IEnumerable<FileSystemInfo> entries;
        if (isRoot)
        {
            // Materialize so that a root we can't open throws here, where the caller reports it.
            entries = new DirectoryInfo(folder).EnumerateFileSystemInfos("*", RootOptions).ToList();
        }
        else
        {
            try
            {
                entries = new DirectoryInfo(folder).EnumerateFileSystemInfos("*", ChildOptions).ToList();
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException)
            {
                // One problem per root, not per folder: a subfolder that vanished or can't be read is skipped.
                return;
            }
        }

        foreach (var entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (entry is DirectoryInfo dir)
            {
                if (root.Mode == Mode.FilesOnly)
                {
                    continue;
                }

                Add(root, dir.FullName, "Folder", sink);
                var descend = depth < root.Depth && !(root.SkipNoisyFolders && NoisyFolders.Contains(dir.Name));
                if (descend)
                {
                    Walk(root, dir.FullName, depth + 1, isRoot: false, sink, cancellationToken);
                }
            }
            else if (root.Mode == Mode.FoldersAndFiles
                || (root.Mode == Mode.FilesOnly && root.Extensions!.Any(e => entry.Name.EndsWith(e, StringComparison.OrdinalIgnoreCase))))
            {
                Add(root, entry.FullName, "File", sink);
            }
        }
    }

    private void Add(Root root, string fullPath, string kind, ICollectorSink sink)
    {
        // Replace the root with its token so the key doesn't depend on the user name or drive letter.
        var tokenPath = root.Token + fullPath[root.Path.TrimEnd('\\').Length..];
        sink.Add(Items.New(Category, tokenPath, tokenPath)
            .Set(Props.Path, fullPath)
            .Set("Kind", kind)
            .Set(Props.Location, root.FriendlyName));
    }

    private static bool SamePath(string a, string b) =>
        string.Equals(Path.TrimEndingDirectorySeparator(a), Path.TrimEndingDirectorySeparator(b), StringComparison.OrdinalIgnoreCase);
}

using InstallChangeTracker.Core.Model;
using InstallChangeTracker.Core.Snapshots;
using Microsoft.Win32;

namespace InstallChangeTracker.App.Windows;

/// <summary>
/// Explorer add-ons: context-menu, drag-drop and property-sheet handlers, static right-click verbs,
/// approved shell extensions and icon overlays.
/// </summary>
public sealed class ShellExtensionCollector : ISnapshotCollector
{
    private const string ShellExtensionsPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Shell Extensions";
    private const string ApprovedPath = ShellExtensionsPath + @"\Approved";
    private const string BlockedPath = ShellExtensionsPath + @"\Blocked";
    private const string OverlaysPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\ShellIconOverlayIdentifiers";

    private static readonly (string Type, string Text)[] HandlerTypes =
    [
        ("*", "all files"),
        ("Directory", "folders"),
        (@"Directory\Background", "folder backgrounds"),
        ("Folder", "folders and special folders"),
        ("AllFilesystemObjects", "all files and folders"),
        ("Drive", "drives"),
    ];

    private static readonly (string Key, string Text)[] HandlerKinds =
    [
        ("ContextMenuHandlers", "Right-click menu"),
        ("DragDropHandlers", "Drag-and-drop menu"),
        ("PropertySheetHandlers", "Properties tabs"),
    ];

    private static readonly string[] VerbTypes = ["*", "Directory", @"Directory\Background", "Folder", "Drive"];

    /// <summary>The Classes root of each hive, with the path spelled as Windows spells it.</summary>
    private static readonly (RegistryHive Hive, string ClassesPath, string ScopeText)[] ClassRoots =
    [
        (RegistryHive.LocalMachine, @"SOFTWARE\Classes", "all users"),
        (RegistryHive.CurrentUser, @"Software\Classes", "current user"),
    ];

    public ItemCategory Category => ItemCategory.ShellExtension;

    public void Collect(ICollectorSink sink, CancellationToken cancellationToken)
    {
        var blocked = ReadBlocked(sink);
        using var clsids = new ClsidLookup(sink);

        foreach (var (hive, classesPath, scopeText) in ClassRoots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var classes = Reg.Open(hive, RegistryView.Registry64, classesPath, sink);
            if (classes is null)
            {
                continue;
            }

            CollectHandlers(classes, hive, scopeText, blocked, clsids, sink, cancellationToken);
            CollectVerbs(classes, hive, classesPath, scopeText, sink, cancellationToken);
        }

        CollectApproved(blocked, sink, cancellationToken);
        CollectOverlays(blocked, clsids, sink, cancellationToken);
    }

    private void CollectHandlers(
        RegistryKey classes, RegistryHive hive, string scopeText, HashSet<string> blocked, ClsidLookup clsids,
        ICollectorSink sink, CancellationToken cancellationToken)
    {
        var hiveShort = Reg.HiveShort(hive);
        foreach (var (type, typeText) in HandlerTypes)
        {
            foreach (var (kindKey, kindText) in HandlerKinds)
            {
                using var handlers = Reg.OpenSub(classes, $@"{type}\shellex\{kindKey}", sink);
                if (handlers is null)
                {
                    continue;
                }

                foreach (var name in Reg.SubKeyNames(handlers, sink))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    using var handler = Reg.OpenSub(handlers, name, sink);
                    var clsid = NormalizeClsid(Reg.Text(handler, null)) ?? NormalizeClsid(name);
                    var (dll, clsidName) = clsid is null ? (null, null) : clsids.Find(clsid);

                    var item = Items.New(Category, $@"Handler|{hiveShort}\{type}\{kindKey}\{name}", clsidName ?? name)
                        .Set(Props.ShellKind, PropValues.ShellHandler)
                        .Set(Props.Clsid, clsid)
                        .Set(Props.Location, $"{kindText} for {typeText} ({scopeText})")
                        .Set("Dll", dll)
                        .Set("Name", clsidName);
                    SetBlocked(item, clsid, blocked);
                    sink.Add(item);
                }
            }
        }
    }

    private void CollectVerbs(
        RegistryKey classes, RegistryHive hive, string classesPath, string scopeText, ICollectorSink sink,
        CancellationToken cancellationToken)
    {
        var hiveShort = Reg.HiveShort(hive);
        foreach (var type in VerbTypes)
        {
            using var shell = Reg.OpenSub(classes, $@"{type}\shell", sink);
            if (shell is null)
            {
                continue;
            }

            var typeText = HandlerTypes.First(t => t.Type == type).Text;
            foreach (var verb in Reg.SubKeyNames(shell, sink))
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var verbKey = Reg.OpenSub(shell, verb, sink);
                if (verbKey is null)
                {
                    continue;
                }

                using var commandKey = Reg.OpenSubQuiet(verbKey, "command");
                var label = Reg.Text(verbKey, null);
                if (string.IsNullOrWhiteSpace(label))
                {
                    label = Reg.Text(verbKey, "MUIVerb");
                }

                var displayName = string.IsNullOrWhiteSpace(label) || Reg.IsResourceString(label) ? verb : label.Replace("&", "");
                var disabled = Reg.Text(verbKey, "LegacyDisable") is not null;

                sink.Add(Items.New(Category, $@"Verb|{hiveShort}\{type}\shell\{verb}", displayName)
                    .Set(Props.ShellKind, PropValues.ShellVerb)
                    .Set(Props.VerbHive, hiveShort)
                    .Set(Props.VerbPath, $@"{classesPath}\{type}\shell\{verb}")
                    .Set(Props.Command, Reg.Text(commandKey, null))
                    .Set("Label", label)
                    .Set(Props.Location, $"Right-click command for {typeText} ({scopeText})")
                    .Set(Props.Enabled, Items.Bool(!disabled)));
            }
        }
    }

    private void CollectApproved(HashSet<string> blocked, ICollectorSink sink, CancellationToken cancellationToken)
    {
        using var approved = Reg.Open(RegistryHive.LocalMachine, RegistryView.Registry64, ApprovedPath, sink);
        if (approved is null)
        {
            return;
        }

        foreach (var name in Reg.ValueNames(approved, sink))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (name.Length == 0)
            {
                continue;
            }

            var clsid = NormalizeClsid(name) ?? name;
            var description = Reg.Text(approved, name);
            var item = Items.New(Category, $"Approved|{name}", string.IsNullOrWhiteSpace(description) ? name : description)
                .Set(Props.ShellKind, PropValues.ShellApproved)
                .Set(Props.Clsid, clsid)
                .Set("Name", description);
            SetBlocked(item, clsid, blocked);
            sink.Add(item);
        }
    }

    private void CollectOverlays(HashSet<string> blocked, ClsidLookup clsids, ICollectorSink sink, CancellationToken cancellationToken)
    {
        using var overlays = Reg.Open(RegistryHive.LocalMachine, RegistryView.Registry64, OverlaysPath, sink);
        if (overlays is null)
        {
            return;
        }

        foreach (var name in Reg.SubKeyNames(overlays, sink))
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var overlay = Reg.OpenSub(overlays, name, sink);
            var clsid = NormalizeClsid(Reg.Text(overlay, null));
            var (dll, clsidName) = clsid is null ? (null, null) : clsids.Find(clsid);

            // Names often start with spaces so they sort first (Explorer only loads the first 15); keep them in the key.
            var displayName = name.Trim();
            var item = Items.New(Category, $"Overlay|{name}", displayName.Length == 0 ? name : displayName)
                .Set(Props.ShellKind, PropValues.ShellOverlay)
                .Set(Props.Clsid, clsid)
                .Set(Props.Location, "File icon overlay")
                .Set("Dll", dll)
                .Set("Name", clsidName);
            SetBlocked(item, clsid, blocked);
            sink.Add(item);
        }
    }

    private static void SetBlocked(SnapshotItem item, string? clsid, HashSet<string> blocked)
    {
        if (clsid is not null && blocked.Contains(clsid))
        {
            item.Set(Props.Blocked, PropValues.True);
        }
    }

    /// <summary>CLSIDs named in either hive's "Shell Extensions\Blocked" key, normalized.</summary>
    private static HashSet<string> ReadBlocked(ICollectorSink sink)
    {
        var blocked = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        {
            using var key = Reg.Open(hive, RegistryView.Registry64, BlockedPath, sink);
            if (key is null)
            {
                continue;
            }

            foreach (var name in Reg.ValueNames(key, sink))
            {
                blocked.Add(NormalizeClsid(name) ?? name);
            }
        }

        return blocked;
    }

    /// <summary>Returns "{XXXXXXXX-...}" in upper case when the text is a braced GUID, else null.</summary>
    internal static string? NormalizeClsid(string? text) =>
        text is not null && Guid.TryParseExact(text.Trim(), "B", out var guid)
            ? guid.ToString("B").ToUpperInvariant()
            : null;

    /// <summary>Finds a CLSID's DLL and friendly name, per-user registrations first. Caches results.</summary>
    private sealed class ClsidLookup(ICollectorSink sink) : IDisposable
    {
        private readonly Dictionary<string, (string? Dll, string? Name)> _cache = new(StringComparer.OrdinalIgnoreCase);
        private readonly RegistryKey? _userClsid = Reg.Open(RegistryHive.CurrentUser, RegistryView.Registry64, @"Software\Classes\CLSID", sink);
        private readonly RegistryKey? _machineClsid = Reg.Open(RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Classes\CLSID", sink);

        public (string? Dll, string? Name) Find(string clsid)
        {
            if (_cache.TryGetValue(clsid, out var found))
            {
                return found;
            }

            found = (null, null);
            foreach (var root in new[] { _userClsid, _machineClsid })
            {
                if (root is null)
                {
                    continue;
                }

                using var key = Reg.OpenSubQuiet(root, clsid);
                if (key is null)
                {
                    continue;
                }

                using var server = Reg.OpenSubQuiet(key, "InprocServer32");
                found = (Reg.Text(server, null), Reg.Text(key, null));
                break;
            }

            _cache[clsid] = found;
            return found;
        }

        public void Dispose()
        {
            _userClsid?.Dispose();
            _machineClsid?.Dispose();
        }
    }
}

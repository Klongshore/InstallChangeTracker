using InstallChangeTracker.Core.Model;
using InstallChangeTracker.Core.Snapshots;
using Microsoft.Win32;

namespace InstallChangeTracker.App.Windows;

/// <summary>Programs that start at sign-in: Run/RunOnce keys, policy Run keys, Winlogon and the Startup folders.</summary>
public sealed class StartupEntryCollector : ISnapshotCollector
{
    private const string CurrentVersion = @"Software\Microsoft\Windows\CurrentVersion";
    private const string RunPath = CurrentVersion + @"\Run";
    private const string RunOncePath = CurrentVersion + @"\RunOnce";
    private const string PolicyRunPath = CurrentVersion + @"\Policies\Explorer\Run";
    private const string WinlogonPath = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Winlogon";
    internal const string ApprovedRoot = CurrentVersion + @"\Explorer\StartupApproved";

    /// <summary>The Task Manager enable/disable key that goes with a source: hive and subkey under StartupApproved.</summary>
    private sealed record Approval(RegistryHive Hive, string SubKey)
    {
        public string Path => $@"{ApprovedRoot}\{SubKey}";
    }

    private sealed record RunSource(
        RegistryHive Hive, RegistryView View, string Path, string KeyPrefix, string Location, string Kind,
        Approval? Approval, string[]? OnlyValues = null);

    public ItemCategory Category => ItemCategory.StartupEntry;

    public void Collect(ICollectorSink sink, CancellationToken cancellationToken)
    {
        var approvals = new ApprovalCache(sink);
        foreach (var source in RunSources())
        {
            cancellationToken.ThrowIfCancellationRequested();
            CollectRunKey(source, approvals, sink, cancellationToken);
        }

        using var shortcuts = new ShortcutResolver();
        CollectFolder(Environment.SpecialFolder.Startup, "UserStartup", "Current user Startup folder",
            new Approval(RegistryHive.CurrentUser, "StartupFolder"), approvals, shortcuts, sink, cancellationToken);
        CollectFolder(Environment.SpecialFolder.CommonStartup, "CommonStartup", "All users Startup folder",
            new Approval(RegistryHive.LocalMachine, "StartupFolder"), approvals, shortcuts, sink, cancellationToken);
    }

    private static IEnumerable<RunSource> RunSources()
    {
        const RegistryHive cu = RegistryHive.CurrentUser;
        const RegistryHive lm = RegistryHive.LocalMachine;
        const RegistryView v64 = RegistryView.Registry64;
        const RegistryView v32 = RegistryView.Registry32;

        yield return new(cu, RegistryView.Default, RunPath, @"HKCU\Run", "HKCU Run key", PropValues.StartupRunKey, new(cu, "Run"));
        yield return new(cu, RegistryView.Default, RunOncePath, @"HKCU\RunOnce", "HKCU RunOnce key", PropValues.StartupRunOnce, null);
        yield return new(lm, v64, RunPath, @"HKLM\Run", "HKLM Run key", PropValues.StartupRunKey, new(lm, "Run"));
        yield return new(lm, v64, RunOncePath, @"HKLM\RunOnce", "HKLM RunOnce key", PropValues.StartupRunOnce, null);
        if (Reg.Has32BitView)
        {
            yield return new(lm, v32, RunPath, @"HKLM32\Run", "HKLM Run key (32-bit)", PropValues.StartupRunKey, new(lm, "Run32"));
            yield return new(lm, v32, RunOncePath, @"HKLM32\RunOnce", "HKLM RunOnce key (32-bit)", PropValues.StartupRunOnce, null);
        }

        yield return new(cu, RegistryView.Default, PolicyRunPath, @"HKCU\Policies\Run", "HKCU policy Run key", PropValues.StartupPolicy, null);
        yield return new(lm, v64, PolicyRunPath, @"HKLM\Policies\Run", "HKLM policy Run key", PropValues.StartupPolicy, null);
        yield return new(lm, v64, WinlogonPath, @"HKLM\Winlogon", "HKLM Winlogon key", PropValues.StartupWinlogon, null,
            ["Shell", "Userinit"]);
    }

    private void CollectRunKey(RunSource source, ApprovalCache approvals, ICollectorSink sink, CancellationToken cancellationToken)
    {
        using var key = Reg.Open(source.Hive, source.View, source.Path, sink);
        if (key is null)
        {
            return;
        }

        var names = source.OnlyValues ?? Reg.ValueNames(key, sink);
        foreach (var name in names)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var command = Reg.Text(key, name);
            if (command is null)
            {
                continue;
            }

            var item = Items.New(Category, $"{source.KeyPrefix}|{name}", name.Length == 0 ? "(Default)" : name)
                .Set(Props.Command, command)
                .Set(Props.Location, source.Location)
                .Set(Props.StartupKind, source.Kind);
            AddApproval(item, source.Approval, name, approvals);
            sink.Add(item);
        }
    }

    private void CollectFolder(
        Environment.SpecialFolder folder, string keyPrefix, string location, Approval approval,
        ApprovalCache approvals, ShortcutResolver shortcuts, ICollectorSink sink, CancellationToken cancellationToken)
    {
        var path = Environment.GetFolderPath(folder);
        if (string.IsNullOrEmpty(path) || !Directory.Exists(path))
        {
            return;
        }

        string[] files;
        try
        {
            files = Directory.GetFiles(path);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Problems.Report(sink, $"the {location}", ex);
            return;
        }

        foreach (var file in files)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var fileName = Path.GetFileName(file);
            if (fileName.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            var command = fileName.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)
                ? shortcuts.Resolve(file) ?? file
                : file;
            var item = Items.New(Category, $"{keyPrefix}|{fileName}", fileName)
                .Set(Props.Command, command)
                .Set(Props.Location, location)
                .Set(Props.StartupKind, PropValues.StartupFolder);
            AddApproval(item, approval, fileName, approvals);
            sink.Add(item);
        }
    }

    private static void AddApproval(SnapshotItem item, Approval? approval, string valueName, ApprovalCache approvals)
    {
        if (approval is null)
        {
            return;
        }

        item.Set(Props.ApprovedHive, Reg.HiveShort(approval.Hive))
            .Set(Props.ApprovedPath, approval.Path)
            .Set(Props.ApprovedValueName, valueName)
            .Set(Props.Enabled, Items.Bool(!approvals.IsDisabled(approval, valueName)));
    }

    /// <summary>Reads each StartupApproved key once and remembers which entries Task Manager has disabled.</summary>
    private sealed class ApprovalCache(ICollectorSink sink)
    {
        private readonly Dictionary<Approval, HashSet<string>> _disabled = [];

        public bool IsDisabled(Approval approval, string valueName)
        {
            if (!_disabled.TryGetValue(approval, out var names))
            {
                names = Load(approval);
                _disabled[approval] = names;
            }

            return names.Contains(valueName);
        }

        private HashSet<string> Load(Approval approval)
        {
            var disabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            // StartupApproved isn't redirected, so HKLM is always read in the 64-bit view.
            var view = approval.Hive == RegistryHive.LocalMachine ? RegistryView.Registry64 : RegistryView.Default;
            using var key = Reg.Open(approval.Hive, view, approval.Path, sink);
            if (key is null)
            {
                return disabled;
            }

            foreach (var name in Reg.ValueNames(key, sink))
            {
                // The first byte is 02/06 when enabled and 01/03 (odd) when disabled in Task Manager.
                if (Reg.Bytes(key, name) is { Length: > 0 } data && (data[0] & 1) == 1)
                {
                    disabled.Add(name);
                }
            }

            return disabled;
        }
    }
}

/// <summary>Resolves .lnk targets with the WScript.Shell COM object. Created lazily; failures just return null.</summary>
internal sealed class ShortcutResolver : IDisposable
{
    private dynamic? _shell;
    private bool _unavailable;

    public string? Resolve(string lnkPath)
    {
        if (_unavailable)
        {
            return null;
        }

        try
        {
            if (_shell is null)
            {
                var type = Type.GetTypeFromProgID("WScript.Shell");
                if (type is null)
                {
                    _unavailable = true;
                    return null;
                }

                _shell = Activator.CreateInstance(type);
            }

            var shortcut = _shell!.CreateShortcut(lnkPath);
            string? target = shortcut.TargetPath;
            string? arguments = shortcut.Arguments;
            if (string.IsNullOrWhiteSpace(target))
            {
                // Advertised (MSI) shortcuts have no plain target.
                return null;
            }

            return string.IsNullOrWhiteSpace(arguments) ? target : $"{target} {arguments}";
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // If the shell object itself couldn't be created, don't try again for every file.
            _unavailable = _shell is null;
            return null;
        }
    }

    public void Dispose()
    {
        if (_shell is not null)
        {
            System.Runtime.InteropServices.Marshal.FinalReleaseComObject((object)_shell);
            _shell = null;
        }
    }
}

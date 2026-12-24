using InstallChangeTracker.Core.Model;
using InstallChangeTracker.Core.Snapshots;
using Microsoft.Win32;

namespace InstallChangeTracker.App.Windows;

/// <summary>Which program opens each file extension (machine default, user default, user choice) and protocol defaults.</summary>
public sealed class FileAssociationCollector : ISnapshotCollector
{
    private const string FileExtsPath = @"Software\Microsoft\Windows\CurrentVersion\Explorer\FileExts";
    private const string UrlAssociationsPath = @"Software\Microsoft\Windows\Shell\Associations\UrlAssociations";

    public ItemCategory Category => ItemCategory.FileAssociation;

    public void Collect(ICollectorSink sink, CancellationToken cancellationToken)
    {
        using var machineClasses = Reg.Open(RegistryHive.LocalMachine, RegistryView.Registry64, @"SOFTWARE\Classes", sink);
        using var userClasses = Reg.Open(RegistryHive.CurrentUser, RegistryView.Default, @"Software\Classes", sink);
        using var fileExts = Reg.Open(RegistryHive.CurrentUser, RegistryView.Default, FileExtsPath, sink);

        var extensions = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var classes in new[] { machineClasses, userClasses })
        {
            if (classes is null)
            {
                continue;
            }

            foreach (var name in Reg.SubKeyNames(classes, sink))
            {
                if (name.StartsWith('.'))
                {
                    extensions.Add(name.ToLowerInvariant());
                }
            }
        }

        foreach (var ext in extensions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var item = Items.New(Category, ext, ext)
                .Set("Machine Default", DefaultValue(machineClasses, ext))
                .Set("User Default", DefaultValue(userClasses, ext))
                .Set("User Choice", fileExts is null ? null : UserChoice(fileExts, ext));
            if (item.Properties.Count > 0)
            {
                sink.Add(item);
            }
        }

        CollectProtocols(sink, cancellationToken);
    }

    private void CollectProtocols(ICollectorSink sink, CancellationToken cancellationToken)
    {
        using var urls = Reg.Open(RegistryHive.CurrentUser, RegistryView.Default, UrlAssociationsPath, sink);
        if (urls is null)
        {
            return;
        }

        foreach (var scheme in Reg.SubKeyNames(urls, sink))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var choice = UserChoice(urls, scheme);
            if (!string.IsNullOrWhiteSpace(choice))
            {
                var key = "protocol:" + scheme.ToLowerInvariant();
                sink.Add(Items.New(Category, key, key).Set("User Choice", choice));
            }
        }
    }

    private static string? DefaultValue(RegistryKey? classes, string ext)
    {
        if (classes is null)
        {
            return null;
        }

        using var key = Reg.OpenSubQuiet(classes, ext);
        return Reg.Text(key, null);
    }

    /// <summary>
    /// The ProgId the user picked. Newer Windows 11 builds write UserChoiceLatest (ProgId either as a value or in a
    /// ProgId subkey) and prefer it over the older UserChoice key.
    /// </summary>
    private static string? UserChoice(RegistryKey parent, string name)
    {
        using var entry = Reg.OpenSubQuiet(parent, name);
        if (entry is null)
        {
            return null;
        }

        using (var latest = Reg.OpenSubQuiet(entry, "UserChoiceLatest"))
        {
            if (latest is not null)
            {
                var progId = Reg.Text(latest, "ProgId");
                if (string.IsNullOrWhiteSpace(progId))
                {
                    using var progIdKey = Reg.OpenSubQuiet(latest, "ProgId");
                    progId = Reg.Text(progIdKey, "ProgId");
                }

                if (!string.IsNullOrWhiteSpace(progId))
                {
                    return progId;
                }
            }
        }

        using var choice = Reg.OpenSubQuiet(entry, "UserChoice");
        return Reg.Text(choice, "ProgId");
    }
}

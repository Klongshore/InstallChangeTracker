using InstallChangeTracker.Core.Model;
using InstallChangeTracker.Core.Snapshots;
using Microsoft.Win32;

namespace InstallChangeTracker.App.Windows;

/// <summary>Programs listed in "Apps and features", read from the Uninstall keys.</summary>
public sealed class InstalledProgramCollector : ISnapshotCollector
{
    private const string UninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";

    private sealed record Source(RegistryHive Hive, RegistryView View, string Scope, string ScopeText);

    public ItemCategory Category => ItemCategory.InstalledProgram;

    public void Collect(ICollectorSink sink, CancellationToken cancellationToken)
    {
        var sources = new List<Source>
        {
            new(RegistryHive.LocalMachine, RegistryView.Registry64, "Machine64", "All users, 64-bit"),
        };
        if (Reg.Has32BitView)
        {
            sources.Add(new(RegistryHive.LocalMachine, RegistryView.Registry32, "Machine32", "All users, 32-bit"));
        }

        // HKCU isn't split into 32- and 64-bit views for this key, so it is read once.
        sources.Add(new(RegistryHive.CurrentUser, RegistryView.Default, "User", "Current user"));

        foreach (var source in sources)
        {
            cancellationToken.ThrowIfCancellationRequested();
            using var uninstall = Reg.Open(source.Hive, source.View, UninstallPath, sink);
            if (uninstall is null)
            {
                continue;
            }

            foreach (var name in Reg.SubKeyNames(uninstall, sink))
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var entry = Reg.OpenSub(uninstall, name, sink);
                var displayName = Reg.Text(entry, "DisplayName");
                if (entry is null || string.IsNullOrWhiteSpace(displayName))
                {
                    continue;
                }

                var item = Items.New(Category, $"{source.Scope}|{name}", displayName)
                    .Set(Props.Version, Reg.Text(entry, "DisplayVersion"))
                    .Set(Props.Publisher, Reg.Text(entry, "Publisher"))
                    .Set(Props.InstallLocation, Reg.Text(entry, "InstallLocation"))
                    .Set(Props.UninstallString, Reg.Text(entry, "UninstallString"))
                    .Set("InstallDate", Reg.Text(entry, "InstallDate"))
                    .Set(Props.Scope, source.ScopeText);
                if (Reg.Int(entry, "SystemComponent") == 1)
                {
                    item.Set("System Component", PropValues.True);
                }

                sink.Add(item);
            }
        }
    }
}

using InstallChangeTracker.Core.Model;
using InstallChangeTracker.Core.Snapshots;
using Microsoft.Win32;

namespace InstallChangeTracker.App.Windows;

/// <summary>Machine and user environment variables, with PATH split into one item per entry.</summary>
public sealed class EnvironmentVariableCollector : ISnapshotCollector
{
    internal const string MachinePath = @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment";
    internal const string UserPath = "Environment";

    /// <summary>The property name that tells a variable item from a PATH entry item.</summary>
    public const string EnvKindProperty = Props.EnvKind;

    public ItemCategory Category => ItemCategory.EnvironmentVariable;

    public void Collect(ICollectorSink sink, CancellationToken cancellationToken)
    {
        Collect(RegistryHive.LocalMachine, RegistryView.Registry64, MachinePath, "Machine", sink, cancellationToken);
        Collect(RegistryHive.CurrentUser, RegistryView.Default, UserPath, "User", sink, cancellationToken);
    }

    private void Collect(
        RegistryHive hive, RegistryView view, string path, string scope, ICollectorSink sink, CancellationToken cancellationToken)
    {
        using var key = Reg.Open(hive, view, path, sink);
        if (key is null)
        {
            return;
        }

        var hiveShort = Reg.HiveShort(hive);
        foreach (var name in Reg.ValueNames(key, sink))
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (name.Length == 0)
            {
                continue;
            }

            // Raw text: "%SystemRoot%\x" stays unexpanded so undo can write back exactly what was there.
            var value = Reg.Text(key, name);
            if (value is null)
            {
                continue;
            }

            var kind = KindName(key, name);
            if (name.Equals("Path", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var entry in value.Split(';').Select(e => e.Trim()).Where(e => e.Length > 0))
                {
                    var normalized = entry.TrimEnd('\\').ToLowerInvariant();
                    sink.Add(Items.New(Category, $"{scope}|Path|{normalized}", entry)
                        .Set(Props.Scope, scope)
                        .Set(Props.Hive, hiveShort)
                        .Set(Props.RegistryPath, path)
                        .Set(Props.ValueName, name)
                        .Set(Props.ValueKind, kind)
                        .Set(Props.PathEntry, entry)
                        .Set(EnvKindProperty, PropValues.EnvPathEntry));
                }

                continue;
            }

            var item = Items.New(Category, $"{scope}|{name}", name)
                .Set(Props.Scope, scope)
                .Set(Props.Hive, hiveShort)
                .Set(Props.RegistryPath, path)
                .Set(Props.ValueName, name)
                .Set(Props.ValueKind, kind)
                .Set(EnvKindProperty, PropValues.EnvVariable);
            // An empty variable is still a variable; keep its (empty) value rather than dropping the property.
            item.Properties[Props.Value] = value;
            sink.Add(item);
        }
    }

    private static string KindName(RegistryKey key, string name)
    {
        try
        {
            return key.GetValueKind(name) switch
            {
                RegistryValueKind.ExpandString => nameof(RegKind.ExpandString),
                RegistryValueKind.MultiString => nameof(RegKind.MultiString),
                RegistryValueKind.DWord => nameof(RegKind.DWord),
                RegistryValueKind.QWord => nameof(RegKind.QWord),
                RegistryValueKind.Binary => nameof(RegKind.Binary),
                _ => nameof(RegKind.String),
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return nameof(RegKind.String);
        }
    }
}

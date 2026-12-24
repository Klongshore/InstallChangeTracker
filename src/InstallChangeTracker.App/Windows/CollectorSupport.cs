using System.Globalization;
using System.Security;
using InstallChangeTracker.Core.Model;
using InstallChangeTracker.Core.Snapshots;
using Microsoft.Win32;

namespace InstallChangeTracker.App.Windows;

/// <summary>Error handling shared by the collectors: report, never throw (except for cancellation).</summary>
internal static class Problems
{
    public static bool IsAccessDenied(Exception ex) => ex is UnauthorizedAccessException or SecurityException;

    public static void Report(ICollectorSink sink, string what, Exception ex) =>
        sink.Problem($"Couldn't read {what}: {ex.Message}", needsAdmin: IsAccessDenied(ex));

    /// <summary>Runs <paramref name="action"/>, turning any failure other than cancellation into a problem.</summary>
    public static void Try(ICollectorSink sink, string what, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Report(sink, what, ex);
        }
    }
}

/// <summary>Small helpers for building items.</summary>
internal static class Items
{
    public static SnapshotItem New(ItemCategory category, string key, string displayName) =>
        new() { Category = category, Key = key, DisplayName = displayName };

    /// <summary>Sets a property, skipping null, empty or whitespace values so absent things stay absent.</summary>
    public static SnapshotItem Set(this SnapshotItem item, string name, string? value)
    {
        if (!string.IsNullOrWhiteSpace(value))
        {
            item.Properties[name] = value;
        }

        return item;
    }

    public static string Bool(bool value) => value ? PropValues.True : PropValues.False;
}

/// <summary>Read-only registry access that reports problems instead of throwing.</summary>
internal static class Reg
{
    /// <summary>On a 32-bit Windows there is no separate 32-bit view, so 32-bit sources would just repeat the 64-bit ones.</summary>
    public static bool Has32BitView => Environment.Is64BitOperatingSystem;

    public static string HiveShort(RegistryHive hive) => hive == RegistryHive.LocalMachine ? "HKLM" : "HKCU";

    /// <summary>Opens a key for reading. Returns null when it doesn't exist or can't be opened (the latter is reported).</summary>
    public static RegistryKey? Open(RegistryHive hive, RegistryView view, string path, ICollectorSink sink)
    {
        try
        {
            using var baseKey = RegistryKey.OpenBaseKey(hive, view);
            return baseKey.OpenSubKey(path, writable: false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            var viewText = view == RegistryView.Registry32 ? " (32-bit view)" : "";
            Problems.Report(sink, $@"{HiveShort(hive)}\{path}{viewText}", ex);
            return null;
        }
    }

    /// <summary>Opens a subkey for reading. Returns null when it doesn't exist or can't be opened (the latter is reported).</summary>
    public static RegistryKey? OpenSub(RegistryKey parent, string name, ICollectorSink sink)
    {
        try
        {
            return parent.OpenSubKey(name, writable: false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Problems.Report(sink, $@"{parent.Name}\{name}", ex);
            return null;
        }
    }

    /// <summary>Opens a subkey for reading, silently returning null on any failure. For optional lookups.</summary>
    public static RegistryKey? OpenSubQuiet(RegistryKey parent, string name)
    {
        try
        {
            return parent.OpenSubKey(name, writable: false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    public static string[] SubKeyNames(RegistryKey key, ICollectorSink sink)
    {
        try
        {
            return key.GetSubKeyNames();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Problems.Report(sink, $"the subkeys of {key.Name}", ex);
            return [];
        }
    }

    public static string[] ValueNames(RegistryKey key, ICollectorSink sink)
    {
        try
        {
            return key.GetValueNames();
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            Problems.Report(sink, $"the values of {key.Name}", ex);
            return [];
        }
    }

    /// <summary>Raw (unexpanded) value as text: numbers in decimal, multi-strings joined with "; ", binary as hex.</summary>
    public static string? Text(RegistryKey? key, string? name)
    {
        if (key is null)
        {
            return null;
        }

        try
        {
            return key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) switch
            {
                null => null,
                string s => s,
                string[] lines => string.Join("; ", lines),
                int i => i.ToString(CultureInfo.InvariantCulture),
                long l => l.ToString(CultureInfo.InvariantCulture),
                byte[] bytes => Convert.ToHexStringLower(bytes),
                var other => other.ToString(),
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>A DWORD value (or a string holding a number); null when missing or not a number.</summary>
    public static int? Int(RegistryKey? key, string name)
    {
        if (key is null)
        {
            return null;
        }

        try
        {
            return key.GetValue(name) switch
            {
                int i => i,
                long l => unchecked((int)l),
                string s when int.TryParse(s, NumberStyles.Integer, CultureInfo.InvariantCulture, out var parsed) => parsed,
                _ => null,
            };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    public static byte[]? Bytes(RegistryKey? key, string name)
    {
        if (key is null)
        {
            return null;
        }

        try
        {
            return key.GetValue(name) as byte[];
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            return null;
        }
    }

    /// <summary>True for "@dll,-123" style resource strings, which aren't readable as-is.</summary>
    public static bool IsResourceString(string? text) => text is not null && text.StartsWith('@');
}

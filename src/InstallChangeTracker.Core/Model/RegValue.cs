namespace InstallChangeTracker.Core.Model;

public enum RegHive { CurrentUser, LocalMachine }

public enum RegView { Default, Registry64, Registry32 }

public enum RegKind { String, ExpandString, MultiString, DWord, QWord, Binary }

/// <summary>Points at one registry value.</summary>
public sealed record RegValueRef(RegHive Hive, string KeyPath, string ValueName, RegView View = RegView.Default)
{
    public string HiveShort => Hive == RegHive.LocalMachine ? "HKLM" : "HKCU";
    public override string ToString() =>
        $@"{HiveShort}\{KeyPath}{(View == RegView.Registry32 ? " (32-bit view)" : "")} : {(ValueName.Length == 0 ? "(Default)" : ValueName)}";
}

/// <summary>
/// A registry value's data as text: strings as-is, multi-strings joined with '\0', numbers in decimal,
/// binary as lowercase hex.
/// </summary>
public sealed record RegData(RegKind Kind, string Data);

public static class RegHives
{
    public static RegHive Parse(string text) => text.ToUpperInvariant() switch
    {
        "HKLM" or "HKEY_LOCAL_MACHINE" or "LOCALMACHINE" => RegHive.LocalMachine,
        "HKCU" or "HKEY_CURRENT_USER" or "CURRENTUSER" => RegHive.CurrentUser,
        _ => throw new FormatException($"Unknown registry hive '{text}'."),
    };

    public static RegKind ParseKind(string? text) =>
        Enum.TryParse<RegKind>(text, ignoreCase: true, out var kind) ? kind : RegKind.String;
}

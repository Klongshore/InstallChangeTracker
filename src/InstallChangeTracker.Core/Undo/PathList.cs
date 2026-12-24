namespace InstallChangeTracker.Core.Undo;

/// <summary>Edits PATH-style values (entries separated by ';') without disturbing the other entries.</summary>
public static class PathList
{
    /// <summary>Removes every entry equal to <paramref name="entry"/>, ignoring case and a trailing backslash.</summary>
    public static string Remove(string pathValue, string entry)
    {
        var target = Normalize(entry);
        var kept = pathValue.Split(';').Where(part => !string.Equals(Normalize(part), target, StringComparison.OrdinalIgnoreCase));
        return string.Join(';', kept);
    }

    public static bool Contains(string pathValue, string entry)
    {
        var target = Normalize(entry);
        return pathValue.Split(';').Any(part => string.Equals(Normalize(part), target, StringComparison.OrdinalIgnoreCase));
    }

    private static string Normalize(string entry) => entry.Trim().Trim('"').TrimEnd('\\');
}

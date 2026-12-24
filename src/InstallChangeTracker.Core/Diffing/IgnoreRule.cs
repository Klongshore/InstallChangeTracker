using InstallChangeTracker.Core.Model;

namespace InstallChangeTracker.Core.Diffing;

/// <summary>
/// Hides changes the user has said are noise. <see cref="Pattern"/> is matched against the item's key and
/// display name, case-insensitively; '*' matches any run of characters. A null category matches all.
/// </summary>
public sealed record IgnoreRule(ItemCategory? Category, string Pattern)
{
    public bool Matches(ItemCategory category, string key, string displayName) =>
        (Category is null || Category == category) && (Glob(Pattern, key) || Glob(Pattern, displayName));

    internal static bool Glob(string pattern, string text)
    {
        // Iterative wildcard match: only '*' is special.
        int p = 0, t = 0, star = -1, mark = 0;
        while (t < text.Length)
        {
            if (p < pattern.Length && pattern[p] != '*' && char.ToUpperInvariant(pattern[p]) == char.ToUpperInvariant(text[t]))
            {
                p++;
                t++;
            }
            else if (p < pattern.Length && pattern[p] == '*')
            {
                star = p++;
                mark = t;
            }
            else if (star >= 0)
            {
                p = star + 1;
                t = ++mark;
            }
            else
            {
                return false;
            }
        }

        while (p < pattern.Length && pattern[p] == '*')
        {
            p++;
        }

        return p == pattern.Length;
    }
}

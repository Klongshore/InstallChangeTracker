using System.Net;
using System.Text;
using InstallChangeTracker.Core.Diffing;
using InstallChangeTracker.Core.Model;
using InstallChangeTracker.Core.Undo;

namespace InstallChangeTracker.Core.Reports;

/// <summary>Writes a comparison as Markdown or a self-contained HTML page.</summary>
public static class DiffReport
{
    public static string ToMarkdown(SnapshotDiff diff, TimeZoneInfo zone, UndoOptions? undoOptions = null)
    {
        var md = new StringBuilder();
        md.AppendLine($"# What changed between \"{diff.Before.Label}\" and \"{diff.After.Label}\"");
        md.AppendLine();
        md.AppendLine($"- **Before:** {Esc(diff.Before.Label)}, {ChangeText.Time(diff.Before.TakenAt, zone)}");
        md.AppendLine($"- **After:** {Esc(diff.After.Label)}, {ChangeText.Time(diff.After.TakenAt, zone)}");
        md.AppendLine($"- **Changes:** {Summary(diff)}");
        md.AppendLine();

        foreach (var warning in diff.Warnings)
        {
            md.AppendLine($"> **Note:** {Esc(warning)}");
            md.AppendLine();
        }

        if (diff.NotCompared.Count > 0)
        {
            md.AppendLine($"Not compared, because only one snapshot has them: {string.Join(", ", diff.NotCompared.Select(ItemCategoryNames.Plural))}.");
            md.AppendLine();
        }

        if (diff.Changes.Count == 0)
        {
            md.AppendLine("No changes were found.");
            return md.ToString();
        }

        foreach (var group in diff.ByCategory())
        {
            md.AppendLine($"## {ItemCategoryNames.Plural(group.Key)} ({group.Count()})");
            md.AppendLine();
            md.AppendLine("| Change | Name | Details | What you can do |");
            md.AppendLine("| --- | --- | --- | --- |");
            foreach (var change in group)
            {
                var proposal = UndoPlanner.Propose(change, undoOptions);
                md.AppendLine($"| {ChangeText.Kind(change.Kind)} | {Esc(change.DisplayName)} | {Esc(ChangeText.DetailsLine(change))} | {Esc(proposal.Explanation)} |");
            }

            md.AppendLine();
        }

        return md.ToString();
    }

    public static string ToHtml(SnapshotDiff diff, TimeZoneInfo zone, UndoOptions? undoOptions = null)
    {
        var h = new StringBuilder();
        var title = $"What changed between \"{diff.Before.Label}\" and \"{diff.After.Label}\"";
        h.AppendLine("<!DOCTYPE html>");
        h.AppendLine("<html lang=\"en\"><head><meta charset=\"utf-8\">");
        h.AppendLine($"<title>{Html(title)}</title>");
        h.AppendLine("""
            <style>
            body{font-family:"Segoe UI",system-ui,sans-serif;margin:2rem auto;max-width:72rem;padding:0 1rem;color:#1f2328;background:#fff}
            h1{font-size:1.5rem}h2{font-size:1.15rem;margin-top:2rem;border-bottom:1px solid #d0d7de;padding-bottom:.3rem}
            table{border-collapse:collapse;width:100%;font-size:.9rem}th,td{text-align:left;vertical-align:top;padding:.4rem .5rem;border-bottom:1px solid #eaeef2}
            th{background:#f6f8fa}td.kind{white-space:nowrap;font-weight:600}.Added{color:#1a7f37}.Removed{color:#cf222e}.Changed{color:#9a6700}
            .note{background:#fff8c5;border:1px solid #d4a72c;padding:.5rem .75rem;border-radius:6px;margin:.5rem 0}
            dl{display:grid;grid-template-columns:max-content 1fr;gap:.2rem 1rem;margin:0}dt{color:#59636e}dd{margin:0;word-break:break-all}
            .meta{color:#59636e}
            @media (prefers-color-scheme: dark){body{background:#0d1117;color:#e6edf3}th{background:#161b22}th,td{border-color:#30363d}
            .note{background:#3b2e00;border-color:#9e6a03}.meta,dt{color:#9198a1}.Added{color:#3fb950}.Removed{color:#f85149}.Changed{color:#d29922}}
            </style></head><body>
            """);
        h.AppendLine($"<h1>{Html(title)}</h1>");
        h.AppendLine($"<p class=\"meta\">Before: {Html(diff.Before.Label)}, {ChangeText.Time(diff.Before.TakenAt, zone)}<br>");
        h.AppendLine($"After: {Html(diff.After.Label)}, {ChangeText.Time(diff.After.TakenAt, zone)}<br>");
        h.AppendLine($"Changes: {Html(Summary(diff))}</p>");
        foreach (var warning in diff.Warnings)
        {
            h.AppendLine($"<p class=\"note\">{Html(warning)}</p>");
        }

        if (diff.NotCompared.Count > 0)
        {
            h.AppendLine($"<p class=\"meta\">Not compared, because only one snapshot has them: {Html(string.Join(", ", diff.NotCompared.Select(ItemCategoryNames.Plural)))}.</p>");
        }

        if (diff.Changes.Count == 0)
        {
            h.AppendLine("<p>No changes were found.</p>");
        }

        foreach (var group in diff.ByCategory())
        {
            h.AppendLine($"<h2>{Html(ItemCategoryNames.Plural(group.Key))} ({group.Count()})</h2>");
            h.AppendLine("<table><thead><tr><th>Change</th><th>Name</th><th>Details</th><th>What you can do</th></tr></thead><tbody>");
            foreach (var change in group)
            {
                var kind = ChangeText.Kind(change.Kind);
                var details = string.Concat(ChangeText.Details(change).Select(d => $"<dt>{Html(d.Name)}</dt><dd>{Html(d.Value)}</dd>"));
                var proposal = UndoPlanner.Propose(change, undoOptions);
                h.AppendLine($"<tr><td class=\"kind {kind}\">{kind}</td><td>{Html(change.DisplayName)}</td><td><dl>{details}</dl></td><td>{Html(proposal.Explanation)}</td></tr>");
            }

            h.AppendLine("</tbody></table>");
        }

        h.AppendLine("<p class=\"meta\">Made by Install Change Tracker.</p>");
        h.AppendLine("</body></html>");
        return h.ToString();
    }

    public static string Summary(SnapshotDiff diff)
    {
        int Count(ChangeKind k) => diff.Changes.Count(c => c.Kind == k);
        var text = $"{Count(ChangeKind.Added)} added, {Count(ChangeKind.Modified)} changed, {Count(ChangeKind.Removed)} removed";
        return diff.IgnoredCount > 0 ? $"{text} ({diff.IgnoredCount} hidden by ignore rules)" : text;
    }

    private static string Html(string text) => WebUtility.HtmlEncode(text);

    private static string Esc(string text) =>
        text.Replace("\\", "\\\\").Replace("|", "\\|").Replace("\r", "").Replace("\n", " ").Replace("<", "&lt;").Replace("*", "\\*").Replace("_", "\\_");
}

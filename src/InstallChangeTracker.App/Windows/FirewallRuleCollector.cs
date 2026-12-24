using InstallChangeTracker.Core.Model;
using InstallChangeTracker.Core.Snapshots;
using Microsoft.Win32;

namespace InstallChangeTracker.App.Windows;

/// <summary>Windows Firewall rules from the local policy store in the registry.</summary>
public sealed class FirewallRuleCollector : ISnapshotCollector
{
    internal const string RulesPath = @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules";

    public ItemCategory Category => ItemCategory.FirewallRule;

    public void Collect(ICollectorSink sink, CancellationToken cancellationToken)
    {
        using var rules = Reg.Open(RegistryHive.LocalMachine, RegistryView.Registry64, RulesPath, sink);
        if (rules is null)
        {
            return;
        }

        foreach (var ruleId in Reg.ValueNames(rules, sink))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var data = Reg.Text(rules, ruleId);
            if (ruleId.Length == 0 || data is null)
            {
                continue;
            }

            var fields = Parse(data);
            string? Field(params string[] names)
            {
                var values = names.Select(n => fields.GetValueOrDefault(n)).Where(v => !string.IsNullOrEmpty(v)).ToList();
                return values.Count == 0 ? null : string.Join(", ", values);
            }

            var name = Field("Name");
            var displayName = string.IsNullOrWhiteSpace(name) || Reg.IsResourceString(name) ? ruleId : name;
            sink.Add(Items.New(Category, ruleId, displayName)
                .Set(Props.RuleId, ruleId)
                .Set(Props.Enabled, Items.Bool(IsActive(fields)))
                .Set("Action", Field("Action"))
                .Set("Direction", Field("Dir"))
                .Set("Protocol", Field("Protocol"))
                // LPort2_10 / LPort2_24 / RPort2_10 carry port ranges and keywords in newer rule versions.
                .Set("Local Ports", Field("LPort", "LPort2_10", "LPort2_24"))
                .Set("Remote Ports", Field("RPort", "RPort2_10"))
                .Set("Program", Field("App"))
                .Set("Service", Field("Svc"))
                .Set("Profile", Field("Profile"))
                .Set("Group", Field("EmbedCtxt")));
        }
    }

    /// <summary>
    /// Parses "v2.33|Action=Allow|Active=TRUE|Dir=In|...|" into fields. Keys can repeat (several profiles or
    /// addresses); repeats are joined with ", ". The leading version segment has no '=' and is skipped.
    /// </summary>
    internal static Dictionary<string, string> Parse(string data)
    {
        var fields = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var segment in data.Split('|', StringSplitOptions.RemoveEmptyEntries))
        {
            var eq = segment.IndexOf('=');
            if (eq <= 0)
            {
                continue;
            }

            var key = segment[..eq];
            var value = segment[(eq + 1)..];
            fields[key] = fields.TryGetValue(key, out var existing) ? $"{existing}, {value}" : value;
        }

        return fields;
    }

    internal static bool IsActive(Dictionary<string, string> fields) =>
        fields.TryGetValue("Active", out var active) && active.Equals("TRUE", StringComparison.OrdinalIgnoreCase);
}

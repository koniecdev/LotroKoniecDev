using System.Text.RegularExpressions;

namespace LotroKoniecDev.Tests.Shared;

/// <summary>
/// Reads the project's Grafana rule file, which the unit test projects copy into <c>TestData</c>.
/// </summary>
internal static class AlertRuleFile
{
    // Each one at its own indent at the start of a line, so the same words inside a rule's text never match.
    private const string RuleUidLine = "\n      - uid: ";
    private const string NextGroupLine = "\n  - orgId:";
    private const string GroupNameLine = "\n    name: ";
    private const string GroupRulesLine = "\n    rules:";
    private const string LineRegexStart = "|~ `";

    private static readonly string FilePath =
        Path.Combine(AppContext.BaseDirectory, "TestData", "lotrokoniecdev-alerts.yaml");

    public static Task<string> ReadAsync() => File.ReadAllTextAsync(FilePath);

    /// <summary>
    /// The rule's own lines, from its uid to the next rule or group. Empty when the file has no such rule.
    /// </summary>
    public static string RuleBlock(string rules, string uid)
    {
        int ruleAt = StartOf(rules, uid);
        if (ruleAt < 0)
        {
            return string.Empty;
        }

        int searchFrom = ruleAt + RuleUidLine.Length;
        int[] nextBlockStarts =
        [
            rules.IndexOf(RuleUidLine, searchFrom, StringComparison.Ordinal),
            rules.IndexOf(NextGroupLine, searchFrom, StringComparison.Ordinal),
            rules.Length
        ];
        return rules[ruleAt..nextBlockStarts.Where(index => index >= 0).Min()];
    }

    /// <summary>
    /// The last group name above the rule starts the rule's group. The header ends where the group's rules
    /// start.
    /// </summary>
    public static string GroupHeader(string rules, string uid)
    {
        int ruleAt = StartOf(rules, uid);
        if (ruleAt < 0)
        {
            return string.Empty;
        }

        int groupAt = rules.LastIndexOf(GroupNameLine, ruleAt, StringComparison.Ordinal);
        if (groupAt < 0)
        {
            return string.Empty;
        }

        int rulesStartAt = rules.IndexOf(GroupRulesLine, groupAt, StringComparison.Ordinal);
        return rules[(groupAt + 1)..(rulesStartAt < 0 ? ruleAt : rulesStartAt)];
    }

    /// <summary>
    /// The regular expression a log rule filters its lines with.
    /// </summary>
    public static Regex LineRegex(string ruleBlock)
    {
        int start = ruleBlock.IndexOf(LineRegexStart, StringComparison.Ordinal) + LineRegexStart.Length;
        return new Regex(ruleBlock[start..ruleBlock.IndexOf('`', start)], RegexOptions.CultureInvariant);
    }

    /// <summary>
    /// The name Prometheus stores a metric under when its unit is only a note in braces.
    /// </summary>
    public static string PrometheusName(string metricName) => metricName.Replace('.', '_');

    private static int StartOf(string rules, string uid) =>
        rules.IndexOf($"{RuleUidLine}{uid}\n", StringComparison.Ordinal);
}

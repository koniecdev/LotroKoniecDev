using System.Text.RegularExpressions;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Health;

/// <summary>
/// The level of a rule decides who hears about it (#1693): <c>page</c> mails at once, <c>warning</c> shows
/// only in the daily report. A wrong level stops the mail about a real outage, with no sign of it.
/// </summary>
public sealed class AlertRuleLevelTests
{
    private const string LevelsOfRules =
        @"^      - uid: (?<uid>\S+)\n(?:(?!      - uid: |          severity: ).*\n)*          severity: (?<level>.+)$";

    // The live box mails, and so does an alert with no box. `$labels.box` would not work: Grafana empties it
    // in a label.
    private const string PageForEveryBoxButStaging =
        "'{{ if eq .Labels.box \"lotro-staging\" }}warning{{ else }}page{{ end }}'";

    private static readonly string RuleFolder = Path.Combine(AppContext.BaseDirectory, "TestData");

    private static readonly Dictionary<string, string> ChosenLevels = new()
    {
        ["lotro-crash-loop"] = "page",
        ["lotro-5xx-rate"] = "page",
        ["lotro-error-log-spike"] = "page",
        ["lotro-translation-save-budget"] = "warning",
        ["lotro-backup-missing"] = "page",
        ["lotro-repo-backup-missing"] = "page",
        ["lotro-unconfirmed-sign-in"] = "warning",
        ["lotro-parked-message"] = "page",
        ["lotro-broker-consumer-detached"] = "page",
        ["lotro-account-event-stuck"] = "page",
        ["fleet-memory-saturation"] = PageForEveryBoxButStaging,
        ["fleet-container-near-memory-limit"] = "warning",
        ["fleet-oom-kill"] = "page",
        ["fleet-swap-in-use"] = "warning",
        ["fleet-swap-nearly-full"] = "warning",
        ["fleet-cpu-saturation"] = "warning",
        ["fleet-disk-low"] = "warning",
        ["fleet-disk-critical"] = "page",
        ["fleet-box-telemetry-absent"] = "page"
    };

    /// <summary>
    /// Every rule of both files, so a new rule needs its line here and nobody mutes it by a copied label.
    /// </summary>
    [Fact]
    public async Task RuleFiles_ShouldGiveEveryRuleItsChosenLevel()
    {
        // Act
        string rules = await File.ReadAllTextAsync(Path.Combine(RuleFolder, "lotrokoniecdev-alerts.yaml"))
            + await File.ReadAllTextAsync(Path.Combine(RuleFolder, "fleet-alerts.yaml"));
        Dictionary<string, string> levels = Regex.Matches(rules, LevelsOfRules, RegexOptions.Multiline)
            .ToDictionary(rule => rule.Groups["uid"].Value, rule => rule.Groups["level"].Value);

        // Assert: both are sorted, because a dictionary has no order of its own.
        levels.OrderBy(rule => rule.Key, StringComparer.Ordinal)
            .ShouldBe(ChosenLevels.OrderBy(rule => rule.Key, StringComparer.Ordinal));
    }
}

using LotroKoniecDev.Tests.Shared;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Health;

/// <summary>
/// The level of each rule that watches the boxes (#1693): <c>page</c> mails at once, <c>warning</c> shows only
/// in the daily report. <c>AlertRuleLevelTests</c> checks the rules of this project.
/// </summary>
public sealed class FleetAlertRuleLevelTests
{
    private static readonly string RuleFilePath =
        Path.Combine(AppContext.BaseDirectory, "TestData", "fleet-alerts.yaml");

    [Theory]
    [InlineData("fleet-container-near-memory-limit", "warning")]
    [InlineData("fleet-oom-kill", "page")]
    [InlineData("fleet-swap-in-use", "warning")]
    [InlineData("fleet-swap-nearly-full", "warning")]
    [InlineData("fleet-cpu-saturation", "warning")]
    [InlineData("fleet-disk-low", "warning")]
    [InlineData("fleet-disk-critical", "page")]
    [InlineData("fleet-box-telemetry-absent", "page")]
    public async Task Rule_ShouldHaveTheLevelTheOwnerChose(string ruleUid, string expectedLevel)
    {
        // Act
        string rule = AlertRuleFile.RuleBlock(await File.ReadAllTextAsync(RuleFilePath), ruleUid);

        // Assert
        rule.ShouldContain($"\n          severity: {expectedLevel}\n", Case.Sensitive);
    }

    /// <summary>
    /// The live box mails, and so does an alert with no box. <c>$labels.box</c> would not work here: Grafana
    /// empties it in a label, and then staging mails too.
    /// </summary>
    [Fact]
    public async Task MemoryRule_ShouldMailForEveryBoxButStaging()
    {
        // Act
        string rule = AlertRuleFile.RuleBlock(await File.ReadAllTextAsync(RuleFilePath), "fleet-memory-saturation");

        // Assert: the template knows only `.Labels`, with a capital letter.
        rule.ShouldContain(
            "\n          severity: '{{ if eq .Labels.box \"lotro-staging\" }}warning{{ else }}page{{ end }}'\n",
            Case.Sensitive);
    }
}

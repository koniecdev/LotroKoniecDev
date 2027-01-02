using LotroKoniecDev.Tests.Shared;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Health;

/// <summary>
/// The level of a rule decides who hears about it (#1693): <c>page</c> mails at once, <c>warning</c> shows
/// only in the daily report. <c>AccountConsumerAlertRuleTests</c> checks the three rules of #1087.
/// </summary>
public sealed class AlertRuleLevelTests
{
    [Theory]
    [InlineData("lotro-crash-loop", "page")]
    [InlineData("lotro-5xx-rate", "page")]
    [InlineData("lotro-error-log-spike", "page")]
    [InlineData("lotro-backup-missing", "page")]
    [InlineData("lotro-repo-backup-missing", "page")]
    [InlineData("lotro-translation-save-budget", "warning")]
    [InlineData("lotro-unconfirmed-sign-in", "warning")]
    public async Task Rule_ShouldHaveTheLevelTheOwnerChose(string ruleUid, string expectedLevel)
    {
        // Act
        string rule = AlertRuleFile.RuleBlock(await AlertRuleFile.ReadAsync(), ruleUid);

        // Assert: Grafana's matcher is case-sensitive, so `Warning` would mail.
        rule.ShouldContain($"\n          severity: {expectedLevel}\n", Case.Sensitive);
    }
}

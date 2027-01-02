using LotroKoniecDev.AuthSystem.API.Pages.Account;
using LotroKoniecDev.Tests.Shared;

namespace LotroKoniecDev.AuthSystem.API.Tests.Unit.Pages.Account;

/// <summary>
/// The Grafana rule <c>lotro-unconfirmed-sign-in</c> counts auth-api's log lines by their text (#1510).
/// A renamed prefix or property would leave the rule with no data, which Grafana reports as OK, so the
/// alert would stop with no sign of it. The project copies the rule file into <c>TestData</c>, and it is
/// a code input in <c>scripts/ci/classify-changes.sh</c>, so an edit to it runs this test.
/// </summary>
public sealed class UnconfirmedSignInLogRuleTests
{
    private const string RuleUid = "lotro-unconfirmed-sign-in";

    [Fact]
    public async Task RuleFile_ShouldReadAuthApiLinesAndFilterOnThePrefixAnchoredToTheTemplateKey()
    {
        // Act
        string rules = await AlertRuleFile.ReadAsync();

        // Assert: a bare-text filter would also match a caller's header or path in a request line.
        AlertRuleFile.RuleBlock(rules, RuleUid).ShouldContain(
            $"container=~\".*auth-api.*\"}} |= `\"@mt\":\"{LoginLogText.EmailNotConfirmedPrefix}`");
        rules.ShouldNotContain($"|= `{LoginLogText.EmailNotConfirmedPrefix}");
    }

    [Fact]
    public async Task RuleFile_ShouldGroupTheRuleByEnvironmentAndTheLoggedAccountId()
    {
        // Act
        string rule = AlertRuleFile.RuleBlock(await AlertRuleFile.ReadAsync(), RuleUid);

        // Assert
        rule.ShouldContain("| json UserId=\"UserId\"");
        rule.ShouldContain("sum by (environment, UserId)");
    }

    /// <summary>
    /// The owner's decision on #1510: every attempt fires, with no threshold and no wait.
    /// </summary>
    [Fact]
    public async Task RuleFile_ShouldFireOnTheFirstLineWithNoWait()
    {
        // Act
        string rule = AlertRuleFile.RuleBlock(await AlertRuleFile.ReadAsync(), RuleUid);

        // Assert
        rule.ShouldContain("for: 0s");
        rule.ShouldContain("evaluator: { type: gt, params: [0] }");
    }

    /// <summary>
    /// The runbook's "ends about an hour after the last attempt" rests on this window.
    /// </summary>
    [Fact]
    public async Task RuleFile_ShouldCountTheAttemptsOfTheLastHour()
    {
        // Act
        string rule = AlertRuleFile.RuleBlock(await AlertRuleFile.ReadAsync(), RuleUid);

        // Assert
        rule.ShouldContain("[1h]))");
        rule.ShouldContain("relativeTimeRange: { from: 3600, to: 0 }");
    }

    /// <summary>
    /// A query Loki refuses (more than 500 accounts in an hour) must show as this alert in the daily report,
    /// never as silence.
    /// </summary>
    [Fact]
    public async Task RuleFile_ShouldStayQuietWithNoLinesAndFireOnAQueryError()
    {
        // Act
        string rule = AlertRuleFile.RuleBlock(await AlertRuleFile.ReadAsync(), RuleUid);

        // Assert
        rule.ShouldContain("noDataState: OK");
        rule.ShouldContain("execErrState: Error");
    }

    /// <summary>
    /// The runbook says that it fires within about 90 seconds, which holds only in the one-minute group.
    /// </summary>
    [Fact]
    public async Task RuleFile_ShouldPutTheRuleInTheOneMinuteGroup()
    {
        // Act
        string groupHeader = AlertRuleFile.GroupHeader(await AlertRuleFile.ReadAsync(), RuleUid);

        // Assert
        groupHeader.Split('\n')[0].Trim().ShouldBe("name: lotrokoniecdev");
        groupHeader.Split('\n').Select(line => line.Trim()).ShouldContain("interval: 1m");
    }

    [Fact]
    public void EmailNotConfirmedTemplate_ShouldNameThePropertyTheRuleExtracts()
    {
        LoginLogText.EmailNotConfirmedTemplate.ShouldContain("{UserId}");
    }
}

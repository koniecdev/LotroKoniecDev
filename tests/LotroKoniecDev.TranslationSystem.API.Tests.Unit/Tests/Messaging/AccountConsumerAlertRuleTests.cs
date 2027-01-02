using System.Text.RegularExpressions;
using LotroKoniecDev.Tests.Shared;
using LotroKoniecDev.TranslationSystem.API.Messaging;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Messaging;

/// <summary>
/// The three Grafana rules of #1087 find the consumers' metrics and log lines by name. A renamed one would
/// leave a rule with no data, which Grafana reports as OK, so the alert would stop with no sign of it. The
/// auth API's suite checks its own half in <c>EmailConsumerAlertRuleTests</c>.
/// </summary>
public sealed class AccountConsumerAlertRuleTests
{
    private const string ParkedMessageRule = "lotro-parked-message";
    private const string ConsumerDetachedRule = "lotro-broker-consumer-detached";
    private const string AccountEventStuckRule = "lotro-account-event-stuck";

    /// <summary>
    /// The highest count of the last minutes, because the broker answers 0 when a queue is too slow to count.
    /// The count is a label, so another parked message is an alert of its own.
    /// </summary>
    [Fact]
    public async Task ParkedMessageRule_ShouldReadTheHighestRecentCountOfTheGauge()
    {
        // Act
        string rule = AlertRuleFile.RuleBlock(await AlertRuleFile.ReadAsync(), ParkedMessageRule);

        // Assert
        string metric = AlertRuleFile.PrometheusName(AccountConsumerStatus.ParkedMessagesGaugeName);
        rule.ShouldContain(
            $"count_values by (environment, queue) (\"messages\", max by (environment, queue) (max_over_time({metric}[5m])) > 0)");
    }

    /// <summary>
    /// Looking back 7 days finds a consumer whose metric disappeared together with its API.
    /// </summary>
    [Fact]
    public async Task ConsumerDetachedRule_ShouldFindEveryQueueSeenInSevenDaysThatIsNotAttachedNow()
    {
        // Act
        string rule = AlertRuleFile.RuleBlock(await AlertRuleFile.ReadAsync(), ConsumerDetachedRule);

        // Assert
        string metric = AlertRuleFile.PrometheusName(AccountConsumerStatus.AttachedGaugeName);
        rule.ShouldContain($"max by (environment, queue) (last_over_time({metric}[7d]))");
        rule.ShouldContain($"unless (max by (environment, queue) ({metric}) == 1)");
        rule.ShouldContain(") * 0 + 1");
    }

    /// <summary>
    /// The owner's decision on #1087: a parked message and a stuck account event mail at once. A detached
    /// consumer mails too, but it waits first, so that a deploy does not mail.
    /// </summary>
    [Theory]
    [InlineData(ParkedMessageRule, "0s")]
    [InlineData(ConsumerDetachedRule, "10m")]
    [InlineData(AccountEventStuckRule, "0s")]
    public async Task Rule_ShouldPageOnTheFirstFindingAfterItsWait(string ruleUid, string expectedWait)
    {
        // Act
        string rules = await AlertRuleFile.ReadAsync();
        string rule = AlertRuleFile.RuleBlock(rules, ruleUid);

        // Assert
        rule.ShouldContain($"\n        for: {expectedWait}\n");
        rule.ShouldContain("severity: page");
        rule.ShouldContain("evaluator: { type: gt, params: [0] }");
        AlertRuleFile.GroupHeader(rules, ruleUid).ShouldContain("interval: 1m");
    }

    [Theory]
    [InlineData(ParkedMessageRule)]
    [InlineData(ConsumerDetachedRule)]
    [InlineData(AccountEventStuckRule)]
    public async Task Rule_ShouldStayQuietWithNoDataAndMailOnAQueryError(string ruleUid)
    {
        // Act
        string rule = AlertRuleFile.RuleBlock(await AlertRuleFile.ReadAsync(), ruleUid);

        // Assert
        rule.ShouldContain("noDataState: OK");
        rule.ShouldContain("execErrState: Error");
    }

    /// <summary>
    /// The level is part of the filter, because the first attempts of a short outage log the same text as
    /// Warnings.
    /// </summary>
    [Fact]
    public async Task AccountEventStuckRule_ShouldCountTheErrorLinesOfTheLastHourInBothApis()
    {
        // Act
        string rule = AlertRuleFile.RuleBlock(await AlertRuleFile.ReadAsync(), AccountEventStuckRule);

        // Assert
        rule.ShouldContain("count_over_time({project=\"lotrokoniecdev\", container=~\".*(auth|tms)-api.*\"}");
        rule.ShouldContain("|= `\"@l\":\"Error\"` |~ `\"@mt\":\"(");
        rule.ShouldContain("[1h]))");
        rule.ShouldContain("relativeTimeRange: { from: 3600, to: 0 }");
    }

    /// <summary>
    /// One alert for the whole API would hide a second stuck account behind the first one for an hour.
    /// </summary>
    [Fact]
    public async Task AccountEventStuckRule_ShouldMailForEachEventAndAccountOnItsOwn()
    {
        // Act
        string rule = AlertRuleFile.RuleBlock(await AlertRuleFile.ReadAsync(), AccountEventStuckRule);

        // Assert
        rule.ShouldContain("sum by (environment, container, EventId, UserId)");
        rule.ShouldContain("| json EventId=\"EventId.Id\", UserId=\"UserId\" [1h]");
    }

    /// <summary>
    /// The rule makes one alert per account from this property. Under another name a second stuck account
    /// would send no mail of its own.
    /// </summary>
    [Fact]
    public void FailedErasureLine_ShouldNameTheAccountAsTheStuckRuleReadsIt()
    {
        // Act
        LogTemplate line = LogTemplates.In(typeof(AccountErasedConsumer).Assembly)
            .Single(template => template.EventId == EventIds.AccountConsumerEraseFailed);

        // Assert
        line.Message.ShouldContain("{UserId}");
    }

    [Fact]
    public async Task AccountEventStuckRule_ShouldMatchTheFailedErasureOfThisApiAndNothingElse()
    {
        // Arrange
        Regex lineRegex = AlertRuleFile.LineRegex(
            AlertRuleFile.RuleBlock(await AlertRuleFile.ReadAsync(), AccountEventStuckRule));

        // Act
        LogTemplate[] matched = [.. LogTemplates.In(typeof(AccountErasedConsumer).Assembly)
            .Where(template => template.Level is not (LogLevel.Information or LogLevel.Warning or LogLevel.Debug))
            .Where(template => lineRegex.IsMatch(template.JsonProperty))];

        // Assert: its attribute has no level, because the consumer logs it as an Error only once the pauses
        // stop growing
        matched.Select(template => template.EventId).ShouldBe([EventIds.AccountConsumerEraseFailed]);
    }
}

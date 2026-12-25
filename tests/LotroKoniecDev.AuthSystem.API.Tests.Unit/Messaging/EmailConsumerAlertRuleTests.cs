using System.Text.RegularExpressions;
using LotroKoniecDev.AuthSystem.API.BackgroundServices;
using LotroKoniecDev.Tests.Shared;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.AuthSystem.API.Tests.Unit.Messaging;

/// <summary>
/// The auth API's half of the three Grafana rules of #1087: its metrics carry the names the rules read, and
/// the stuck event rule matches exactly the lines about an unfinished deletion or a message with no route.
/// The rest of the rules is checked in the translation API's <c>AccountConsumerAlertRuleTests</c>.
/// </summary>
public sealed class EmailConsumerAlertRuleTests
{
    private const string AccountEventStuckRule = "lotro-account-event-stuck";

    [Theory]
    [InlineData("lotro-parked-message", EmailConsumerStatus.ParkedMessagesGaugeName, "[5m]")]
    [InlineData("lotro-broker-consumer-detached", EmailConsumerStatus.AttachedGaugeName, "[7d]")]
    public async Task Rule_ShouldReadTheGaugeTheEmailConsumerReports(string ruleUid, string gaugeName, string window)
    {
        // Act
        string rule = AlertRuleFile.RuleBlock(await AlertRuleFile.ReadAsync(), ruleUid);

        // Assert
        rule.ShouldContain($"_over_time({AlertRuleFile.PrometheusName(gaugeName)}{window})");
    }

    /// <summary>
    /// A new "GDPR " Error line changes this list, so whoever adds it decides whether it should mail.
    /// </summary>
    [Fact]
    public async Task AccountEventStuckRule_ShouldMatchTheErrorLinesOfAnUnfinishedDeletionAndAMessageWithNoRoute()
    {
        // Arrange
        Regex lineRegex = AlertRuleFile.LineRegex(
            AlertRuleFile.RuleBlock(await AlertRuleFile.ReadAsync(), AccountEventStuckRule));

        // Act
        int[] matched = [.. LogTemplates.In(typeof(EmailConsumerStatus).Assembly)
            .Where(template => template.Level is LogLevel.Error && lineRegex.IsMatch(template.JsonProperty))
            .Select(template => template.EventId)];

        // Assert
        matched.ShouldBe(
            [
                EventIds.GdprDeletionFinalizerUserFailed,
                EventIds.GdprDeletionFinalizerUserReadFailed,
                EventIds.GdprDeletionFinalizerRunFailed,
                EventIds.GdprErasedAccountMessagesScrubFailed,
                EventIds.GdprErasuresAnnounceFailed,
                EventIds.OutboxMessageUnroutable
            ],
            ignoreOrder: true);
    }

    /// <summary>
    /// The rule makes one alert per account from this property. Under another name a second stuck account
    /// would send no mail of its own.
    /// </summary>
    [Theory]
    [InlineData(EventIds.GdprDeletionFinalizerUserFailed)]
    [InlineData(EventIds.GdprDeletionFinalizerUserReadFailed)]
    public void LineAboutOneAccount_ShouldNameTheAccountAsTheStuckRuleReadsIt(int eventId)
    {
        // Act
        LogTemplate line = LogTemplates.In(typeof(EmailConsumerStatus).Assembly)
            .Single(template => template.EventId == eventId);

        // Assert
        line.Message.ShouldContain("{UserId}");
    }

    /// <summary>
    /// A line whose caller picks the level could turn into an Error later and mail with no change here.
    /// </summary>
    [Fact]
    public async Task AccountEventStuckRule_ShouldMatchOnlyOneLineThatHasNoFixedLevel()
    {
        // Arrange
        Regex lineRegex = AlertRuleFile.LineRegex(
            AlertRuleFile.RuleBlock(await AlertRuleFile.ReadAsync(), AccountEventStuckRule));

        // Act
        int[] matched = [.. LogTemplates.In(typeof(EmailConsumerStatus).Assembly)
            .Where(template => template.Level is LogLevel.None && lineRegex.IsMatch(template.JsonProperty))
            .Select(template => template.EventId)];

        // Assert: the erasure logs it as Information or a Warning, never as an Error
        matched.ShouldBe([EventIds.GdprErasureNoLongerWaiting]);
    }
}

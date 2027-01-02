using System.Text.RegularExpressions;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Health;

/// <summary>
/// One route of the Grafana notification policies is always muted, and it must take only the alerts that the
/// daily report shows instead (#1693). A wrong matcher there stops the mail about a real outage, with no sign
/// of it.
/// </summary>
public sealed class AlertRoutingTests
{
    private const string ReceiverLine = @"^ +(- )?receiver: (?<receiver>.+)$";
    private const string MatcherLine = @"^ +- \['(?<label>[^']+)', '(?<operator>[^']+)', '(?<value>[^']+)'\]$";

    private static readonly string PolicyFilePath =
        Path.Combine(AppContext.BaseDirectory, "TestData", "notification-policies.yaml");

    /// <summary>
    /// A rule with no level or a misspelt one still mails, and so does a rule of the guest stack, which the
    /// daily report does not show.
    /// </summary>
    [Theory]
    [InlineData("warning", "lotro-translation-save-budget", true)]
    [InlineData("warning", "fleet-swap-in-use", true)]
    [InlineData("page", "lotro-5xx-rate", false)]
    [InlineData("page", "fleet-disk-critical", false)]
    [InlineData("", "lotro-5xx-rate", false)]
    [InlineData("warnin", "lotro-5xx-rate", false)]
    [InlineData("warning", "guest-rule", false)]
    public async Task MutedRoute_ShouldTakeOnlyOurOwnWarnings(string severity, string ruleUid, bool expected)
    {
        // Arrange
        Dictionary<string, string> labels = new()
        {
            ["severity"] = severity,
            ["__alert_rule_uid__"] = ruleUid
        };

        // Act: an alert takes the route when every matcher of it holds.
        string policies = await File.ReadAllTextAsync(PolicyFilePath);
        bool isTaken = Regex.Matches(policies, MatcherLine, RegexOptions.Multiline)
            .All(matcher => Holds(matcher, labels));

        // Assert
        isTaken.ShouldBe(expected);
    }

    /// <summary>
    /// The root policy mails the owner, and the muted route is the only other one. A second route could take a
    /// <c>page</c> alert somewhere else, and the test above reads the matchers of one route.
    /// </summary>
    [Fact]
    public async Task Policies_ShouldMailTheOwnerAndHoldOneRouteWithTwoMatchers()
    {
        // Act
        string policies = await File.ReadAllTextAsync(PolicyFilePath);

        // Assert
        Regex.Matches(policies, ReceiverLine, RegexOptions.Multiline)
            .Select(line => line.Groups["receiver"].Value)
            .ShouldBe(["owner-email", "owner-email"]);
        Regex.Count(policies, "_matchers:").ShouldBe(1);
        Regex.Count(policies, "(mute|active)_time_intervals:").ShouldBe(1);
        Regex.Count(policies, MatcherLine, RegexOptions.Multiline).ShouldBe(2);
    }

    [Fact]
    public async Task MutedRoute_ShouldBeMutedOnEveryDayOfTheWeek()
    {
        // Act
        string policies = await File.ReadAllTextAsync(PolicyFilePath);

        // Assert: nothing may follow the weekdays, because a time of day there would narrow the mute.
        policies.ShouldContain("\n        mute_time_intervals:\n          - report-only\n");
        policies.ShouldContain(
            "\n    name: report-only\n    time_intervals:\n      - weekdays: ['sunday:saturday']\n\npolicies:\n");
    }

    /// <summary>
    /// The four operators of Alertmanager. It anchors a regular expression at both ends.
    /// </summary>
    private static bool Holds(Match matcher, Dictionary<string, string> labels)
    {
        string actual = labels[matcher.Groups["label"].Value];
        string wanted = matcher.Groups["value"].Value;
        string pattern = $"^(?:{wanted})$";

        return matcher.Groups["operator"].Value switch
        {
            "=" => actual == wanted,
            "!=" => actual != wanted,
            "=~" => Regex.IsMatch(actual, pattern),
            "!~" => !Regex.IsMatch(actual, pattern),
            string unknown => throw new InvalidOperationException($"Alertmanager has no operator '{unknown}'.")
        };
    }
}

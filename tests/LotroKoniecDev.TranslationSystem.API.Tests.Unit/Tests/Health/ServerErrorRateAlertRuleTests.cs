using System.Text.RegularExpressions;
using LotroKoniecDev.Tests.Shared;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Health;

/// <summary>
/// The 5xx rule leaves out the deep <c>/health</c>: its 503 means that a dependency is down, not that a
/// request failed, and the daily ping asks it many times in a row (#1087).
/// </summary>
public sealed class ServerErrorRateAlertRuleTests
{
    private const string ServerErrorRateRule = "lotro-5xx-rate";
    private const string RequestCountSelector = @"http_server_request_duration_seconds_count\{[^}]*\}";

    /// <summary>
    /// The failed requests, the zero for a service with none, and all requests: a filter missing from one of
    /// them gives a wrong rate.
    /// </summary>
    [Fact]
    public async Task ServerErrorRateRule_ShouldLeaveTheDeepHealthCheckOutOfEveryRequestCount()
    {
        // Act
        string rule = AlertRuleFile.RuleBlock(await AlertRuleFile.ReadAsync(), ServerErrorRateRule);
        string[] requestCounts = [.. Regex.Matches(rule, RequestCountSelector).Select(match => match.Value)];

        // Assert
        requestCounts.Length.ShouldBe(3);
        requestCounts.ShouldAllBe(requestCount => requestCount.Contains("http_route!=\"/health\"", StringComparison.Ordinal));
    }
}

using System.Diagnostics.Metrics;
using LotroKoniecDev.Tests.Shared;
using LotroKoniecDev.TranslationSystem.API.Messaging;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Messaging;

/// <summary>
/// What the two metrics of the account event consumer say (#1087).
/// </summary>
public sealed class AccountConsumerStatusTests
{
    private readonly IMeterFactory _meterFactory =
        new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>();

    [Fact]
    public void AttachedGauge_BeforeTheFirstAttach_ShouldReportZeroForTheWorkQueue()
    {
        // Arrange
        _ = new AccountConsumerStatus(_meterFactory);

        // Act
        IReadOnlyList<GaugeValue> values = GaugeReader.Read(_meterFactory, AccountConsumerStatus.AttachedGaugeName);

        // Assert: a consumer that never attached must alert like one that lost its queue
        values.ShouldBe([new GaugeValue("tms.account-erased", 0)]);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public void AttachedGauge_AfterAReport_ShouldSayWhatWasReportedLast(bool isAttached, long expected)
    {
        // Arrange
        AccountConsumerStatus status = new(_meterFactory);
        status.ReportAttached(!isAttached);

        // Act
        status.ReportAttached(isAttached);

        // Assert
        GaugeReader.Read(_meterFactory, AccountConsumerStatus.AttachedGaugeName)
            .ShouldBe([new GaugeValue("tms.account-erased", expected)]);
    }

    [Fact]
    public void ParkedMessagesGauge_BeforeTheFirstCount_ShouldReportNothing()
    {
        // Arrange
        _ = new AccountConsumerStatus(_meterFactory);

        // Act
        IReadOnlyList<GaugeValue> values = GaugeReader.Read(_meterFactory, AccountConsumerStatus.ParkedMessagesGaugeName);

        // Assert
        values.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(0u)]
    [InlineData(1u)]
    [InlineData(uint.MaxValue)]
    public void ParkedMessagesGauge_AfterACount_ShouldReportItForTheParkingQueue(uint count)
    {
        // Arrange
        AccountConsumerStatus status = new(_meterFactory);

        // Act
        status.ReportParkedMessages(count);

        // Assert
        GaugeReader.Read(_meterFactory, AccountConsumerStatus.ParkedMessagesGaugeName)
            .ShouldBe([new GaugeValue("tms.account-erased.dlq", count)]);
    }

    /// <summary>
    /// Prometheus adds a unit to the name it stores a metric under, except a note in braces. With another
    /// unit the alert rules would look for a name that does not exist.
    /// </summary>
    [Theory]
    [InlineData(AccountConsumerStatus.AttachedGaugeName, "{consumer}")]
    [InlineData(AccountConsumerStatus.ParkedMessagesGaugeName, "{message}")]
    public void Gauge_ShouldCarryAUnitThatPrometheusLeavesOutOfTheName(string gaugeName, string expectedUnit)
    {
        // Arrange
        _ = new AccountConsumerStatus(_meterFactory);

        // Act
        string? unit = GaugeReader.ReadUnit(_meterFactory, gaugeName);

        // Assert
        unit.ShouldBe(expectedUnit);
    }
}

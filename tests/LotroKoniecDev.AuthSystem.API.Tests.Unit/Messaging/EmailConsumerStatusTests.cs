using System.Diagnostics.Metrics;
using LotroKoniecDev.Tests.Shared;
using LotroKoniecDev.AuthSystem.API.BackgroundServices;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.AuthSystem.API.Tests.Unit.Messaging;

/// <summary>
/// What the two metrics of the e-mail consumer say (#1087).
/// </summary>
public sealed class EmailConsumerStatusTests
{
    private readonly IMeterFactory _meterFactory =
        new ServiceCollection().AddMetrics().BuildServiceProvider().GetRequiredService<IMeterFactory>();

    [Fact]
    public void AttachedGauge_BeforeTheFirstAttach_ShouldReportZeroForTheWorkQueue()
    {
        // Arrange
        _ = new EmailConsumerStatus(_meterFactory);

        // Act
        IReadOnlyList<GaugeValue> values = GaugeReader.Read(_meterFactory, EmailConsumerStatus.AttachedGaugeName);

        // Assert: a consumer that never attached must alert like one that lost its queue
        values.ShouldBe([new GaugeValue("emails.send", 0)]);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 0)]
    public void AttachedGauge_AfterAReport_ShouldSayWhatWasReportedLast(bool isAttached, long expected)
    {
        // Arrange
        EmailConsumerStatus status = new(_meterFactory);
        status.ReportAttached(!isAttached);

        // Act
        status.ReportAttached(isAttached);

        // Assert
        GaugeReader.Read(_meterFactory, EmailConsumerStatus.AttachedGaugeName)
            .ShouldBe([new GaugeValue("emails.send", expected)]);
    }

    [Fact]
    public void ParkedMessagesGauge_BeforeTheFirstCount_ShouldReportNothing()
    {
        // Arrange
        _ = new EmailConsumerStatus(_meterFactory);

        // Act
        IReadOnlyList<GaugeValue> values = GaugeReader.Read(_meterFactory, EmailConsumerStatus.ParkedMessagesGaugeName);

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
        EmailConsumerStatus status = new(_meterFactory);

        // Act
        status.ReportParkedMessages(count);

        // Assert
        GaugeReader.Read(_meterFactory, EmailConsumerStatus.ParkedMessagesGaugeName)
            .ShouldBe([new GaugeValue("emails.send.dlq", count)]);
    }

    /// <summary>
    /// Prometheus adds a unit to the name it stores a metric under, except a note in braces. With another
    /// unit the alert rules would look for a name that does not exist.
    /// </summary>
    [Theory]
    [InlineData(EmailConsumerStatus.AttachedGaugeName, "{consumer}")]
    [InlineData(EmailConsumerStatus.ParkedMessagesGaugeName, "{message}")]
    public void Gauge_ShouldCarryAUnitThatPrometheusLeavesOutOfTheName(string gaugeName, string expectedUnit)
    {
        // Arrange
        _ = new EmailConsumerStatus(_meterFactory);

        // Act
        string? unit = GaugeReader.ReadUnit(_meterFactory, gaugeName);

        // Assert
        unit.ShouldBe(expectedUnit);
    }
}

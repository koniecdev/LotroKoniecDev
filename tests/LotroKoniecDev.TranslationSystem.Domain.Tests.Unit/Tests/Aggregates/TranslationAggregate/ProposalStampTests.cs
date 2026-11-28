using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Services;

namespace LotroKoniecDev.TranslationSystem.Domain.Tests.Unit.Tests.Aggregates.TranslationAggregate;

/// <summary>The one deploy-window test of spec 0014 that the domain, the links and #1388 share.</summary>
public sealed class ProposalStampTests
{
    private static readonly DateTimeOffset Stamp = new(2026, 11, 28, 12, 0, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(true, 0, true, false)]
    [InlineData(true, 0, false, false)]
    [InlineData(true, 1, true, true)]
    [InlineData(true, 1, false, true)]
    [InlineData(false, 0, true, true)]
    [InlineData(false, 0, false, false)]
    public void IsOutOfStep_ForEachStampAndTextState_ShouldMatchTheSpec(
        bool hasStamp, int ticksAfterStamp, bool hasTranslatedText, bool expected)
    {
        // Arrange
        DateTimeOffset? stampAt = hasStamp ? Stamp : null;
        DateTimeOffset updatedAt = Stamp.AddTicks(ticksAfterStamp);

        // Act
        bool outOfStep = ProposalStamp.IsOutOfStep(stampAt, updatedAt, hasTranslatedText);

        // Assert
        outOfStep.ShouldBe(expected);
    }

    [Fact]
    public void IsOutOfStep_SameInstantInAnotherOffset_ShouldBeInStep()
    {
        // Arrange: the database hands back UTC, a caller may hold another offset of the same instant.
        DateTimeOffset inWarsaw = Stamp.ToOffset(TimeSpan.FromHours(1));

        // Act
        bool outOfStep = ProposalStamp.IsOutOfStep(Stamp, inWarsaw, hasTranslatedText: true);

        // Assert
        outOfStep.ShouldBeFalse();
    }
}

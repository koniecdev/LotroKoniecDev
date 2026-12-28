using System.Text.Json;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;

namespace LotroKoniecDev.TranslationSystem.Domain.Tests.Unit.Tests.Primitives;

public sealed class GlossaryChangeIdTests
{
    [Fact]
    public void Create_ShouldGenerateVersion7Guid()
    {
        // Act
        GlossaryChangeId id = GlossaryChangeId.Create();

        // Assert
        id.Value.ShouldNotBe(Guid.Empty);
        id.Value.Version.ShouldBe(7);
    }

    [Fact]
    public void Create_WithEmptyGuid_ShouldThrowArgumentException()
    {
        // Assert
        Should.Throw<ArgumentException>(() => GlossaryChangeId.Create(Guid.Empty));
    }

    [Fact]
    public void JsonSerialization_ShouldRoundTripAsPlainGuid()
    {
        // Arrange
        GlossaryChangeId id = GlossaryChangeId.Create();

        // Act
        string json = JsonSerializer.Serialize(id);
        GlossaryChangeId deserialized = JsonSerializer.Deserialize<GlossaryChangeId>(json);

        // Assert
        json.ShouldBe($"\"{id.Value}\"");
        deserialized.ShouldBe(id);
    }
}

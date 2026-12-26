using System.Text.Json;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;

namespace LotroKoniecDev.TranslationSystem.Domain.Tests.Unit.Tests.Primitives;

public sealed class GlossaryEntryIdTests
{
    [Fact]
    public void Create_ShouldGenerateVersion7Guid()
    {
        // Act
        GlossaryEntryId id = GlossaryEntryId.Create();

        // Assert
        id.Value.ShouldNotBe(Guid.Empty);
        id.Value.Version.ShouldBe(7);
    }

    [Fact]
    public void Create_WithEmptyGuid_ShouldThrowArgumentException()
    {
        // Assert
        Should.Throw<ArgumentException>(() => GlossaryEntryId.Create(Guid.Empty));
    }

    [Fact]
    public void JsonSerialization_ShouldRoundTripAsPlainGuid()
    {
        // Arrange
        GlossaryEntryId id = GlossaryEntryId.Create();

        // Act
        string json = JsonSerializer.Serialize(id);
        GlossaryEntryId deserialized = JsonSerializer.Deserialize<GlossaryEntryId>(json);

        // Assert
        json.ShouldBe($"\"{id.Value}\"");
        deserialized.ShouldBe(id);
    }
}

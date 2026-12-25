using System.Text.Json;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CatalogEntryAggregate;

namespace LotroKoniecDev.TranslationSystem.Domain.Tests.Unit.Tests.Primitives;

public sealed class CatalogEntryIdTests
{
    [Fact]
    public void Create_ShouldGenerateVersion7Guid()
    {
        // Act
        CatalogEntryId id = CatalogEntryId.Create();

        // Assert
        id.Value.ShouldNotBe(Guid.Empty);
        id.Value.Version.ShouldBe(7);
    }

    [Fact]
    public void Create_WithEmptyGuid_ShouldThrowArgumentException()
    {
        // Assert
        Should.Throw<ArgumentException>(() => CatalogEntryId.Create(Guid.Empty));
    }

    [Fact]
    public void JsonSerialization_ShouldRoundTripAsPlainGuid()
    {
        // Arrange
        CatalogEntryId id = CatalogEntryId.Create();

        // Act
        string json = JsonSerializer.Serialize(id);
        CatalogEntryId deserialized = JsonSerializer.Deserialize<CatalogEntryId>(json);

        // Assert
        json.ShouldBe($"\"{id.Value}\"");
        deserialized.ShouldBe(id);
    }
}

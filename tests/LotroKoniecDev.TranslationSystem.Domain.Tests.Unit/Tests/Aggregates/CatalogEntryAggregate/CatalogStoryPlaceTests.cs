using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Services;

namespace LotroKoniecDev.TranslationSystem.Domain.Tests.Unit.Tests.Aggregates.CatalogEntryAggregate;

public sealed class CatalogStoryPlaceTests
{
    [Fact]
    public void Of_VolumesAndBooks_ShouldPutThemInTheOrderOfTheStory()
    {
        // Arrange
        string[] inOrder =
        [
            "Epic - Vol. I, Prologue",
            "Epic - Vol. I, Book 1: Stirrings in the Darkness",
            "Epic - Vol. I, Book 9: The Shores of Evendim",
            "Epic - Vol. I, Book 10: The City of the Kings",
            "Epic - Vol. II, Book 9: Fortress of the Nazgûl",
            "Epic - Vol. III, Prologue: Messages from Lórien",
            "Epic - Vol. III, Book 14: The Waters of Isengard",
            "Epic - Vol. III, Interlude: The Grey Company",
            "Epic - Vol. IV, Book 1: The Road to Gondor",
            "Epic - Vol. V, Book 1: A Time of Celebration",
            "Epic - Vol. IX, Book 1: Not Written Yet",
            "Angmar Reborn"
        ];

        // Act
        IEnumerable<string> sorted = inOrder.Order(StringComparer.Ordinal).OrderBy(CatalogStoryPlace.Of);

        // Assert
        sorted.ShouldBe(inOrder);
    }

    [Theory]
    [InlineData("Epic")]
    [InlineData("Before the Shadow, Book 1")]
    [InlineData("Epic - Vol. ABC, Book 1: No Number")]
    [InlineData("Epic - Vol. 1, Book 1: No Roman Number")]
    [InlineData("The Epic - Vol. I, Book 1")]
    [InlineData("")]
    public void Of_NameOutsideTheVolumes_ShouldComeAfterAllOfThem(string name)
    {
        // Act
        CatalogStoryPlace place = CatalogStoryPlace.Of(name);

        // Assert
        place.ShouldBeGreaterThan(CatalogStoryPlace.Of("Epic - Vol. X, Interlude: The Last One"));
    }

    /// <summary>The name comes from an uploaded file, and a number that fits no integer would fail the whole start page.</summary>
    [Theory]
    [InlineData("Epic - Vol. I, Book 12345: Too Far")]
    [InlineData("Epic - Vol. I, Book 99999999999: Far Too Far")]
    public void Of_BookNumberThatIsTooLong_ShouldStandAfterTheBooksOfItsVolume(string name)
    {
        // Act
        CatalogStoryPlace place = CatalogStoryPlace.Of(name);

        // Assert
        place.ShouldBeGreaterThan(CatalogStoryPlace.Of("Epic - Vol. I, Book 9999: The Last Book"));
        place.ShouldBeLessThan(CatalogStoryPlace.Of("Epic - Vol. II, Prologue"));
    }

    /// <summary>The contract of <see cref="IComparable{T}"/>: null stands before every value.</summary>
    [Fact]
    public void CompareTo_Null_ShouldComeAfterIt()
    {
        // Arrange
        CatalogStoryPlace first = CatalogStoryPlace.Of("Epic - Vol. I, Prologue");

        // Act
        int order = first.CompareTo(null);

        // Assert
        order.ShouldBePositive();
    }

    [Fact]
    public void Of_NullName_ShouldThrow()
    {
        // Act
        Action read = () => CatalogStoryPlace.Of(null!);

        // Assert
        read.ShouldThrow<ArgumentNullException>().ParamName.ShouldBe("name");
    }
}

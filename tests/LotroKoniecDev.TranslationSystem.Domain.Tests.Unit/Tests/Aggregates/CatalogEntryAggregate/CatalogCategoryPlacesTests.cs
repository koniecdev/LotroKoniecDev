using LotroKoniecDev.Tests.Shared;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Services;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CatalogEntryAggregate.Enums;

namespace LotroKoniecDev.TranslationSystem.Domain.Tests.Unit.Tests.Aggregates.CatalogEntryAggregate;

public sealed class CatalogCategoryPlacesTests
{
    [Fact]
    public void Of_EveryCategoryOfUpdate503_ShouldStandWhereTheTicketSays()
    {
        // Arrange
        string[] expected =
        [
            .. CatalogCategoriesOfUpdate503.Rows.Select(row => $"{row.Kind} {row.Category} -> {row.Group} {row.Zone}")
        ];

        // Act
        IReadOnlyDictionary<string, CatalogCategoryPlace> places = PlacesOfUpdate503();

        // Assert
        CatalogCategoriesOfUpdate503.Rows.Count.ShouldBe(501);
        CatalogCategoriesOfUpdate503.Rows
            .Select(row => $"{row.Kind} {row.Category} -> {places[row.Category].Group} {places[row.Category].Zone}")
            .ShouldBe(expected);
        places.Values.ShouldAllBe(place => place.IsKnown);
    }

    [Fact]
    public void Of_NewPartOfAKnownZone_ShouldStandInThatZone()
    {
        // Act
        CatalogCategoryPlace place = PlacesOfUpdate503("Moria: The New Halls")["Moria: The New Halls"];

        // Assert
        place.ShouldBe(new CatalogCategoryPlace(CatalogCategoryGroup.Zones, "Moria", "The New Halls", IsKnown: true));
    }

    [Fact]
    public void Of_NewZoneWithParts_ShouldMakeTheZone()
    {
        // Act
        IReadOnlyDictionary<string, CatalogCategoryPlace> places =
            CatalogCategoryPlaces.Of(["Newland: East", "Newland: West", "Newland"]);

        // Assert
        places["Newland: East"].ShouldBe(new CatalogCategoryPlace(CatalogCategoryGroup.Zones, "Newland", "East", IsKnown: true));
        places["Newland: West"].ShouldBe(new CatalogCategoryPlace(CatalogCategoryGroup.Zones, "Newland", "West", IsKnown: true));
        places["Newland"].ShouldBe(new CatalogCategoryPlace(CatalogCategoryGroup.Zones, "Newland", "Newland", IsKnown: true));
    }

    [Fact]
    public void Of_PartWithAColonOfItsOwn_ShouldStandInTheZoneBeforeTheFirstOne()
    {
        // Act
        CatalogCategoryPlace place = CatalogCategoryPlaces.Of(["Newland: East: The Old Road"])["Newland: East: The Old Road"];

        // Assert
        place.ShouldBe(new CatalogCategoryPlace(CatalogCategoryGroup.Zones, "Newland", "East: The Old Road", IsKnown: true));
    }

    [Fact]
    public void Of_SpacesAroundTheColon_ShouldNotGoIntoTheNameOfTheZone()
    {
        // Act: a list is asked with the shown name, and every text a caller types is trimmed.
        IReadOnlyDictionary<string, CatalogCategoryPlace> places = CatalogCategoryPlaces.Of(["Newland : East", "Newland"]);

        // Assert
        places["Newland : East"].ShouldBe(new CatalogCategoryPlace(CatalogCategoryGroup.Zones, "Newland", "East", IsKnown: true));
        places["Newland"].Zone.ShouldBe("Newland");
    }

    [Theory]
    [InlineData("300", true)]
    [InlineData("0", true)]
    [InlineData("", false)]
    [InlineData("-1", false)]
    [InlineData("Book 9", false)]
    [InlineData("٣", false)]
    public void IsNumber_Name_ShouldBeTrueOnlyForDigits(string name, bool expected)
    {
        // Act
        bool isNumber = CatalogCategoryPlaces.IsNumber(name);

        // Assert
        isNumber.ShouldBe(expected);
    }

    [Fact]
    public void IsNumber_NullName_ShouldThrow()
    {
        // Act
        Action read = () => CatalogCategoryPlaces.IsNumber(null!);

        // Assert
        read.ShouldThrow<ArgumentNullException>().ParamName.ShouldBe("name");
    }

    [Theory]
    [InlineData("Tirith Rhaw", CatalogCategoryGroup.PvP)]
    [InlineData("tírith rhaw", CatalogCategoryGroup.PvP)]
    [InlineData("Song of Waves and Wind", CatalogCategoryGroup.Story)]
    [InlineData("Return to Carn Dum: The Last Fight", CatalogCategoryGroup.Instances)]
    public void Of_AnotherSpellingOfAKnownName_ShouldKeepItsPlace(string name, CatalogCategoryGroup expected)
    {
        // Act
        CatalogCategoryPlace place = CatalogCategoryPlaces.Of([name])[name];

        // Assert
        place.ShouldBe(new CatalogCategoryPlace(expected, Zone: null, Part: null, IsKnown: true));
    }

    [Theory]
    [InlineData("A Brand New Thing")]
    [InlineData("254")]
    [InlineData(": Nothing before")]
    [InlineData("Nothing after: ")]
    public void Of_NameNoRuleFits_ShouldBeOtherAndNotKnown(string name)
    {
        // Act
        CatalogCategoryPlace place = PlacesOfUpdate503(name)[name];

        // Assert
        place.ShouldBe(new CatalogCategoryPlace(CatalogCategoryGroup.Other, Zone: null, Part: null, IsKnown: false));
    }

    [Theory]
    [InlineData("Harvest Festival: The Haunted Burrow", CatalogCategoryGroup.Festivals)]
    [InlineData("Fornost: Wraith of Fire", CatalogCategoryGroup.Instances)]
    [InlineData("Special: The First of Many", CatalogCategoryGroup.Other)]
    [InlineData("Crafting Hall: The Forge", CatalogCategoryGroup.Crafting)]
    public void Of_NewNameUnderANameOfAnotherGroup_ShouldFollowThatGroupAndMakeNoZone(
        string name,
        CatalogCategoryGroup expected)
    {
        // Act
        CatalogCategoryPlace place = PlacesOfUpdate503(name)[name];

        // Assert
        place.ShouldBe(new CatalogCategoryPlace(expected, Zone: null, Part: null, IsKnown: true));
    }

    [Fact]
    public void Of_NewPartUnderANameThatBelongsToAnotherZone_ShouldStandInThatZone()
    {
        // Act
        CatalogCategoryPlace place = CatalogCategoryPlaces.Of(["Southern Mirkwood: Dol Guldur"])["Southern Mirkwood: Dol Guldur"];

        // Assert
        place.ShouldBe(new CatalogCategoryPlace(CatalogCategoryGroup.Zones, "Mirkwood", "Dol Guldur", IsKnown: true));
    }

    [Fact]
    public void Of_NameOfAPartThatOneZoneHas_ShouldStandInThatZone()
    {
        // Act
        CatalogCategoryPlace place = CatalogCategoryPlaces.Of(["Newland: The East", "East"])["East"];

        // Assert
        place.ShouldBe(new CatalogCategoryPlace(CatalogCategoryGroup.Zones, "Newland", "East", IsKnown: true));
    }

    [Fact]
    public void Of_NameOfAPartThatTwoZonesShare_ShouldBeOtherAndNotKnown()
    {
        // Act: both Eastern Gondor and King's Gondor have a Lossarnach.
        CatalogCategoryPlace place = PlacesOfUpdate503("Lossarnach")["Lossarnach"];

        // Assert
        place.ShouldBe(new CatalogCategoryPlace(CatalogCategoryGroup.Other, Zone: null, Part: null, IsKnown: false));
    }

    [Fact]
    public void Of_NameOfAZoneThatIsAlsoAPartOfAnotherOne_ShouldStandInItsOwnZone()
    {
        // Act
        CatalogCategoryPlace place = CatalogCategoryPlaces.Of(["Farland: Newland", "Newland: East", "Newland"])["Newland"];

        // Assert
        place.ShouldBe(new CatalogCategoryPlace(CatalogCategoryGroup.Zones, "Newland", "Newland", IsKnown: true));
    }

    /// <summary>The list folds the zone that a caller typed, so any text must have a place and none may throw.</summary>
    [Theory]
    [MemberData(nameof(NaughtyStringCases.All), MemberType = typeof(NaughtyStringCases))]
    public void Of_HostileName_ShouldGiveItOnePlace(string name)
    {
        // Act
        IReadOnlyDictionary<string, CatalogCategoryPlace> places = CatalogCategoryPlaces.Of([name, $"Moria: {name}"]);

        // Assert
        places.Count.ShouldBe(2);
    }

    [Fact]
    public void Of_DeedsWithoutTheQuests_ShouldNotKnowAZoneThatOnlyQuestsName()
    {
        // Act: the place depends on the names of the quests too, and that is why nobody stores it (ADR-0086).
        IReadOnlyDictionary<string, CatalogCategoryPlace> places = CatalogCategoryPlaces.Of(["Dunland", "Angmar"]);

        // Assert
        places["Dunland"].IsKnown.ShouldBeFalse();
        places["Angmar"].Zone.ShouldBe("Angmar");
    }

    [Theory]
    [InlineData("Ikorban Valley: Ambarûl", "Ikorban Valley")]
    [InlineData("The Mordor: Udûn", "The Mordor")]
    public void Of_ZoneTheGameSpellsAnotherWay_ShouldShowTheSpellingOfTheGame(string name, string expected)
    {
        // Act
        CatalogCategoryPlace place = CatalogCategoryPlaces.Of([name])[name];

        // Assert
        place.Zone.ShouldBe(expected);
    }

    [Fact]
    public void Of_TwoSpellingsOfOneZone_ShouldShowTheSameOneForBothInAnyOrder()
    {
        // Arrange
        string[] names = ["Newländ: West", "Newland: East"];

        // Act
        IReadOnlyDictionary<string, CatalogCategoryPlace> places = CatalogCategoryPlaces.Of(names);
        IReadOnlyDictionary<string, CatalogCategoryPlace> placesTheOtherWay = CatalogCategoryPlaces.Of([.. names.Reverse()]);

        // Assert
        places.Values.Select(place => place.Zone).ShouldBe(["Newland", "Newland"]);
        placesTheOtherWay.Values.Select(place => place.Zone).ShouldBe(["Newland", "Newland"]);
    }

    [Fact]
    public void Of_TheSameNameTwice_ShouldGiveOnePlace()
    {
        // Act
        IReadOnlyDictionary<string, CatalogCategoryPlace> places = CatalogCategoryPlaces.Of(["Shire", "Shire"]);

        // Assert
        places.Keys.ShouldBe(["Shire"]);
    }

    [Fact]
    public void Of_NoNames_ShouldGiveNoPlaces()
    {
        // Act
        IReadOnlyDictionary<string, CatalogCategoryPlace> places = CatalogCategoryPlaces.Of([]);

        // Assert
        places.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("The Cape of Umbar", "cape of umbar")]
    [InlineData("Khûd Zagin", "khud zagin")]
    [InlineData("LOTHLÓRIEN", "lothlorien")]
    [InlineData("Theodred", "theodred")]
    [InlineData("Mo\uFFFEria", "mo ria")]
    [InlineData("", "")]
    public void Fold_Name_ShouldDropAccentsLetterCaseAndTheArticle(string name, string expected)
    {
        // Act
        string folded = CatalogCategoryPlaces.Fold(name);

        // Assert
        folded.ShouldBe(expected);
    }

    [Fact]
    public void Fold_HalfOfASurrogatePair_ShouldReplaceIt()
    {
        // Act
        string folded = CatalogCategoryPlaces.Fold("Moria" + '\uD800');

        // Assert
        folded.ShouldBe("moria\uFFFD");
    }

    [Fact]
    public void Of_NullNames_ShouldThrow()
    {
        // Act
        Action place = () => CatalogCategoryPlaces.Of(null!);

        // Assert
        place.ShouldThrow<ArgumentNullException>().ParamName.ShouldBe("names");
    }

    [Fact]
    public void Fold_NullName_ShouldThrow()
    {
        // Act
        Action fold = () => CatalogCategoryPlaces.Fold(null!);

        // Assert
        fold.ShouldThrow<ArgumentNullException>().ParamName.ShouldBe("name");
    }

    private static IReadOnlyDictionary<string, CatalogCategoryPlace> PlacesOfUpdate503(params string[] newNames) =>
        CatalogCategoryPlaces.Of([.. CatalogCategoriesOfUpdate503.Rows.Select(row => row.Category), .. newNames]);
}

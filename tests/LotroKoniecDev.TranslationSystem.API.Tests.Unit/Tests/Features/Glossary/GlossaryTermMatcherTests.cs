using LotroKoniecDev.TranslationSystem.API.Features.Glossary;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.GlossaryEntryAggregate;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Features.Glossary;

public sealed class GlossaryTermMatcherTests
{
    [Theory]
    [InlineData("Stout-axe[D]", "Stout-axe")]
    [InlineData(@"Welcome!\nHunter", "Hunter")]
    [InlineData(@"\qHunter\q", "Hunter")]
    [InlineData("the Order of\nthe Eye", "Order of the Eye")]
    [InlineData("a HUNTER waits", "Hunter")]
    [InlineData("Shirriff's hat", "Shirriff")]
    [InlineData("the Shirriffs' hats", "Shirriff")]
    [InlineData("Two Watches", "Watch")]
    [InlineData("<rgb=#FF0000>Hunter</rgb>", "Hunter")]
    [InlineData("a Half-elf", "Elf")]
    [InlineData("Hunter Trainer", "… Trainer")]
    [InlineData("hunter hunter", "Hunter")]
    [InlineData("Hunter Trainer", "Trainer ...")]
    [InlineData("the Hunter's Pond", "Hunter’s Pond")]
    [InlineData("the Hunter’s Pond", "Hunter's Pond")]
    [InlineData("the Hunter", @"\qHunter\q")]
    public void FindIn_ATermAsAWholeWord_ShouldFindIt(string sourceText, string term)
    {
        // Act
        IReadOnlyList<GlossaryEntryReadModel> found = Find(sourceText, Entry(term));

        // Assert
        found.ShouldHaveSingleItem().EnglishTerm.ShouldBe(term);
    }

    [Theory]
    [InlineData("Huntress", "Hunter")]
    [InlineData("the Hunterette", "Hunter")]
    [InlineData("Bounderss", "Bounder")]
    [InlineData("myhunter", "Hunter")]
    [InlineData("Hunter2", "Hunter")]
    [InlineData("2Hunter", "Hunter")]
    [InlineData("the eel", "Elf")]
    [InlineData("", "Hunter")]
    [InlineData("<--DO_NOT_TOUCH!--> wolves", "Touch")]
    public void FindIn_ATermInsideALongerWordOrMissing_ShouldNotFindIt(string sourceText, string term)
    {
        // Act
        IReadOnlyList<GlossaryEntryReadModel> found = Find(sourceText, Entry(term));

        // Assert
        found.ShouldBeEmpty();
    }

    [Theory]
    [InlineData("Rangers of the North", new[] { "Rangers of the North" })]
    [InlineData("a Ranger and the Rangers of the North", new[] { "Ranger", "Rangers of the North" })]
    [InlineData("Rangers", new[] { "Ranger" })]
    public void FindIn_OverlappingTerms_ShouldKeepTheLongerOne(string sourceText, string[] expectedTerms)
    {
        // Act
        IReadOnlyList<GlossaryEntryReadModel> found =
            Find(sourceText, Entry("Ranger"), Entry("Rangers of the North"), Entry("North"));

        // Assert
        found.Select(entry => entry.EnglishTerm).ShouldBe(expectedTerms);
    }

    [Fact]
    public void FindIn_TwoTermsWithTheSameSpan_ShouldKeepTheOneWithTheLongerName()
    {
        // Act: "Deed" reaches "deeds" only with its plural, "Deeds" is the word itself.
        IReadOnlyList<GlossaryEntryReadModel> found = Find("your deeds", Entry("Deed"), Entry("Deeds"));

        // Assert
        found.ShouldHaveSingleItem().EnglishTerm.ShouldBe("Deeds");
    }

    [Fact]
    public void FindIn_TwoTermsThatShareAWord_ShouldKeepTheLongerAndNotTheRestOfTheOther()
    {
        // Act
        IReadOnlyList<GlossaryEntryReadModel> found =
            Find("the Great East Road Inn", Entry("Great East Road"), Entry("Road Inn"));

        // Assert
        found.ShouldHaveSingleItem().EnglishTerm.ShouldBe("Great East Road");
    }

    [Fact]
    public void FindIn_SeveralTerms_ShouldReturnThemInTheOrderOfTheText()
    {
        // Act
        IReadOnlyList<GlossaryEntryReadModel> found =
            Find("The Warden, the Hunter and the Warden", Entry("Hunter"), Entry("Warden"));

        // Assert
        found.Select(entry => entry.EnglishTerm).ShouldBe(["Warden", "Hunter"]);
    }

    [Fact]
    public void FindIn_OneTermWithTwoEntries_ShouldReturnBothOrderedByTheirPolish()
    {
        // Act
        IReadOnlyList<GlossaryEntryReadModel> found =
            Find("Stout-axe", Entry("stout-axe", "mocny topór"), Entry("Stout-axe", "Krzepki Topór"));

        // Assert
        found.Select(entry => entry.PolishTerm).ShouldBe(["Krzepki Topór", "mocny topór"]);
    }

    [Fact]
    public void FindIn_WithNoCandidates_ShouldReturnNothing()
    {
        // Act
        IReadOnlyList<GlossaryEntryReadModel> found = Find("Speak with Shirriff Bunce.");

        // Assert
        found.ShouldBeEmpty();
    }

    [Fact]
    public void FindIn_ATermAfterALongerWordThatStartsWithIt_ShouldFindTheLaterPlace()
    {
        // Act
        IReadOnlyList<GlossaryEntryReadModel> found = Find("the Hunterette and a Hunter", Entry("Hunter"));

        // Assert
        found.ShouldHaveSingleItem().EnglishTerm.ShouldBe("Hunter");
    }

    [Fact]
    public void FindIn_ATermInsideALongerTermAndLaterAlone_ShouldFindBoth()
    {
        // Act
        IReadOnlyList<GlossaryEntryReadModel> found =
            Find("the Rangers of the North and a Ranger", Entry("Ranger"), Entry("Rangers of the North"));

        // Assert
        found.Select(entry => entry.EnglishTerm).ShouldBe(["Rangers of the North", "Ranger"]);
    }

    private static IReadOnlyList<GlossaryEntryReadModel> Find(string sourceText, params GlossaryEntryReadModel[] entries) =>
        GlossaryTermMatcher.FindIn(GlossaryTermText.Flatten(sourceText).ToLowerInvariant(), entries);

    private static GlossaryEntryReadModel Entry(string englishTerm, string polishTerm = "termin") => new(
        GlossaryEntryId.Create(),
        englishTerm,
        polishTerm,
        Note: null,
        OtherPolishForms: string.Empty,
        WarnsWhenMissing: true,
        GlossaryTermText.LiteralOf(englishTerm),
        IsRemoved: false,
        GlossaryChangeId.Create());
}

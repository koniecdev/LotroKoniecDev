using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Services;

namespace LotroKoniecDev.TranslationSystem.Domain.Tests.Unit.Tests.Aggregates.TranslationAggregate;

/// <summary>
/// The texts are the groups measured on prod (#1421) and the edges next to them. A text the rule misses only
/// stays on the translators' list, so every doubtful one is a "no".
/// </summary>
public sealed class NothingToTranslateRuleTests
{
    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("..")]
    [InlineData("…")]
    [InlineData("…[ps]")]
    [InlineData("...[ps]")]
    [InlineData("[e]")]
    [InlineData("[e][PS]")]
    [InlineData("...[nps]")]
    [InlineData("[vps]")]
    [InlineData("100%")]
    [InlineData("1")]
    [InlineData("<--DO_NOT_TOUCH!-->")]
    [InlineData("(<--DO_NOT_TOUCH!-->, <--DO_NOT_TOUCH!-->)")]
    [InlineData("<--DO_NOT_TOUCH!-->[ps]")]
    public void Matches_ATextWithNoLetterLeft_ShouldBeTrue(string english)
    {
        // Act
        bool matches = NothingToTranslateRule.Matches(english);

        // Assert
        matches.ShouldBeTrue();
    }

    /// <summary>The game writes its line break as the two typed characters backslash and n (ADR-0039).</summary>
    [Theory]
    [InlineData(@"\n")]
    [InlineData(@"\n\n")]
    [InlineData(@"\n ")]
    [InlineData(@"...\n")]
    [InlineData(@"<--DO_NOT_TOUCH!-->\n<--DO_NOT_TOUCH!-->")]
    [InlineData("\n")]
    public void Matches_ATextOfOnlyLineBreaks_ShouldBeTrue(string english)
    {
        // Act
        bool matches = NothingToTranslateRule.Matches(english);

        // Assert
        matches.ShouldBeTrue();
    }

    [Theory]
    [InlineData("DNT")]
    [InlineData("dnt - x")]
    [InlineData("'DNT - Blah!'")]
    [InlineData("DNT, thanks")]
    [InlineData("DNT -- will not be seen")]
    [InlineData("TBD")]
    [InlineData("This is your objective description.")]
    public void Matches_ADeveloperNote_ShouldBeTrue(string english)
    {
        // Act
        bool matches = NothingToTranslateRule.Matches(english);

        // Assert
        matches.ShouldBeTrue();
    }

    [Theory]
    [InlineData("A")]
    [InlineData("ż")]
    [InlineData("... and")]
    [InlineData(@"\nWord")]
    [InlineData(@"\north")]
    [InlineData(@"\N")]
    [InlineData(@"\t")]
    [InlineData(@"\q<--DO_NOT_TOUCH!-->\q")]
    [InlineData("<--DO_NOT_TOUCH!--> gold")]
    [InlineData("[nvps]")]
    [InlineData("[n=ps]")]
    [InlineData("[é]")]
    public void Matches_ATextWithALetterLeft_ShouldBeFalse(string english)
    {
        // Act
        bool matches = NothingToTranslateRule.Matches(english);

        // Assert
        matches.ShouldBeFalse();
    }

    /// <summary>Taking one token out never joins the text around it into another one.</summary>
    [Theory]
    [InlineData("[<--DO_NOT_TOUCH!-->e]")]
    [InlineData(@"\<--DO_NOT_TOUCH!-->n")]
    [InlineData(@"[\ne]")]
    public void Matches_ATokenThatOnlyAppearsAfterARemoval_ShouldBeFalse(string english)
    {
        // Act
        bool matches = NothingToTranslateRule.Matches(english);

        // Assert
        matches.ShouldBeFalse();
    }

    [Theory]
    [InlineData("Do DNT this")]
    [InlineData(" DNT")]
    [InlineData("''DNT")]
    [InlineData("<DNT>")]
    [InlineData("DNT3")]
    [InlineData("DNT_foo")]
    [InlineData("tbd")]
    [InlineData("TBD ")]
    [InlineData("TBD.")]
    [InlineData("TBD - Blah!")]
    [InlineData("this is your objective description.")]
    [InlineData("This is your objective description. Kill the wolves.")]
    public void Matches_ATextThatOnlyLooksLikeADeveloperNote_ShouldBeFalse(string english)
    {
        // Act
        bool matches = NothingToTranslateRule.Matches(english);

        // Assert
        matches.ShouldBeFalse();
    }

    [Fact]
    public void Matches_WithNull_ShouldThrowArgumentNullException()
    {
        // Act
        Action match = () => NothingToTranslateRule.Matches(null!);

        // Assert
        match.ShouldThrow<ArgumentNullException>();
    }
}

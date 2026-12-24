using LotroKoniecDev.Tests.Shared;
using LotroKoniecDev.TranslationSystem.API.Features.Translations;
using Microsoft.AspNetCore.Http;
using Microsoft.Net.Http.Headers;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Features.Translations;

/// <summary>The website sends back only a tag of this shape (#1589), so the shape is a contract (docs/API.md).</summary>
public sealed class TranslatedTextETagTests
{
    [Theory]
    [InlineData(null, "\"none\"")]
    [InlineData("Witaj", "\"d90cb981c2ef03e9\"")]
    public void Of_AText_ShouldBeAlwaysTheSame(string? shownText, string expected)
    {
        TranslatedTextETag.Of(shownText).ShouldBe(expected);
    }

    [Theory]
    [InlineData("Witaj", "witaj")]
    [InlineData("Witaj", "Witaj ")]
    [InlineData("Witaj", "Witaj\n")]
    [InlineData("Linia\nLinia", "Linia\r\nLinia")]
    [InlineData("mogę", "mogą")]
    [InlineData("none", null)]
    public void Of_DifferentTexts_ShouldDiffer(string first, string? second)
    {
        TranslatedTextETag.Of(first).ShouldNotBe(TranslatedTextETag.Of(second));
    }

    [Theory]
    [MemberData(nameof(NaughtyStringCases.All), MemberType = typeof(NaughtyStringCases))]
    public void Of_AnyText_ShouldBeAQuotedRunOfAtMost64AsciiLettersOrDigits(string shownText)
    {
        // Act
        string tag = TranslatedTextETag.Of(shownText);

        // Assert
        tag.Length.ShouldBeInRange(3, 66);
        tag[0].ShouldBe('"');
        tag[^1].ShouldBe('"');
        tag[1..^1].ShouldAllBe(character => char.IsAsciiLetterOrDigit(character));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("*")]
    [InlineData("abc")]
    public void SentWith_NoReadableTag_ShouldBeEmpty(string? ifMatch)
    {
        TranslatedTextETag.SentWith(RequestWith(ifMatch)).ShouldBeEmpty();
    }

    [Fact]
    public void SentWith_AListOfTags_ShouldHoldEachOne()
    {
        // Act
        IReadOnlyList<EntityTagHeaderValue> tags = TranslatedTextETag.SentWith(RequestWith("\"abc\", \"none\""));

        // Assert
        tags.Select(tag => tag.Tag.Value).ShouldBe(["\"abc\"", "\"none\""]);
    }

    [Theory]
    [InlineData("\"none\"", true)]
    [InlineData("\"abc\", \"none\"", true)]
    [InlineData("W/\"none\"", false)]
    [InlineData("\"abc\"", false)]
    public void IsNamedBy_OnARowWithNoText_ShouldTakeOnlyItsStrongTag(string ifMatch, bool expected)
    {
        TranslatedTextETag.IsNamedBy(TranslatedTextETag.SentWith(RequestWith(ifMatch)), null).ShouldBe(expected);
    }

    private static HttpRequest RequestWith(string? ifMatch)
    {
        DefaultHttpContext context = new();
        if (ifMatch is not null)
        {
            context.Request.Headers.IfMatch = ifMatch;
        }

        return context.Request;
    }
}

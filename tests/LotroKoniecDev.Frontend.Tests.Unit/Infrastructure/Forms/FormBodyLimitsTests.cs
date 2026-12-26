using LotroKoniecDev.Frontend.Infrastructure.Forms;
using LotroKoniecDev.TranslationSystem.Primitives.Constants;

namespace LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.Forms;

public sealed class FormBodyLimitsTests
{
    [Theory]
    [InlineData('a')]
    [InlineData('ł')]
    [InlineData('\u20AC')]
    public void MaxBytes_ShouldHoldTheEditorsFormWithTwoOfTheLongestTexts(char character)
    {
        // Arrange: the text and what the field showed before any typing. The euro sign takes nine bytes, the
        // most of any character in a text.
        string longestText = new(character, DatFormatConstants.MaxTranslatedTextLength);
        using FormUrlEncodedContent form = new(new Dictionary<string, string>
        {
            ["_handler"] = "save",
            ["__RequestVerificationToken"] = new string('t', 512),
            ["DraftField"] = longestText,
            ["ShownTextField"] = longestText,
            ["SaveAction"] = "next"
        });

        // Act
        long size = form.Headers.ContentLength.ShouldNotBeNull();

        // Assert
        size.ShouldBeLessThan(FormBodyLimits.MaxBytes);
    }
}

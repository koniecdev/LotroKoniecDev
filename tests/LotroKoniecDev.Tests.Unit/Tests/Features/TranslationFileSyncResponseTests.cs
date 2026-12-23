using LotroKoniecDev.Application.Features.TranslationFileSyncing;

namespace LotroKoniecDev.Tests.Unit.Tests.Features;

public sealed class TranslationFileSyncResponseTests
{
    [Theory]
    [InlineData(
        "limit 1234",
        "The translation file on the server is too large for this version; continuing with the local translation file. limit 1234")]
    [InlineData(
        null,
        "The translation file on the server is too large for this version; continuing with the local translation file.")]
    public void ToString_TheServersFileIsOverTheSizeLimit_SaysItIsTooLargeAndThatTheLocalFileStays(string? detail, string expected)
    {
        // Arrange: the CLI prints this line, and it must not say that the server was down (#1381).
        TranslationFileSyncResponse response = new(TranslationFileSyncOutcome.ResponseTooLargeUsedCache, detail);

        // Act
        string text = response.ToString();

        // Assert
        text.ShouldBe(expected);
    }
}

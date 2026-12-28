using LotroKoniecDev.Frontend.Components.Pages.Translations;
using LotroKoniecDev.Frontend.Infrastructure.Errors;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.Translations;

public sealed class StaleTextRefusalTests
{
    private const string SeenTag = "\"seen\"";

    [Theory]
    [InlineData(SeenTag)]
    [InlineData("")]
    [InlineData(null)]
    public async Task FindRowToShowAsync_WhenTheRowReadBeforeTheSaveAlreadyHadAnotherText_ShowsItWithNoSecondRead(string? seenTag)
    {
        TranslationDetailResponse readBeforeTheSave = Row("\"other\"");
        int reads = 0;

        TranslationDetailResponse? shown = await StaleTextRefusal.FindRowToShowAsync(readBeforeTheSave, seenTag, () =>
        {
            reads++;
            return Task.FromResult(ApiResult.Success(Row("\"newer\"")));
        });

        shown.ShouldBeSameAs(readBeforeTheSave);
        reads.ShouldBe(0);
    }

    [Fact]
    public async Task FindRowToShowAsync_WhenSomeoneSavedAfterThatRead_ShowsTheRowReadAgain()
    {
        TranslationDetailResponse now = Row("\"other\"");

        TranslationDetailResponse? shown = await StaleTextRefusal.FindRowToShowAsync(
            Row(SeenTag), SeenTag, () => Task.FromResult(ApiResult.Success(now)));

        shown.ShouldBeSameAs(now);
    }

    [Fact]
    public async Task FindRowToShowAsync_WhenTheSecondReadFails_HasNoRowToShow()
    {
        TranslationDetailResponse? shown = await StaleTextRefusal.FindRowToShowAsync(
            Row(SeenTag),
            SeenTag,
            () => Task.FromResult(ApiResult.Failure<TranslationDetailResponse>(ApiProblemCopy.StatusOnly(503))));

        shown.ShouldBeNull();
    }

    private static TranslationDetailResponse Row(string textTag) =>
        new(
            TranslationId.Create(),
            FileId: 620756992,
            GossipId: 1,
            SourceText: "Hello.",
            ArgsOrder: null,
            ArgsId: null,
            TranslatedText: "Cześć.",
            PreviousSourceText: null,
            Submitter: null,
            Approver: null,
            TranslationStatus.Draft,
            CreatedAt: DateTimeOffset.UnixEpoch,
            UpdatedAt: DateTimeOffset.UnixEpoch)
        {
            TranslatedTextETag = textTag
        };
}

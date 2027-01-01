using LotroKoniecDev.Frontend.Components.Pages.Translations;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.Translations;

/// <summary>The labels of a row (spec 0014, owner decisions of 2026-12-28 on #1345).</summary>
public sealed class TranslationStatusBadgesTests : BunitContext
{
    private static readonly DateTimeOffset SentBackAt = new(2026, 7, 1, 22, 30, 0, TimeSpan.Zero);

    [Theory]
    [InlineData(TranslationStatus.Untranslated, false, false, "Nieprzetłumaczone")]
    [InlineData(TranslationStatus.Untranslated, false, true, "Odrzucone")]
    [InlineData(TranslationStatus.Draft, false, false, "Wersja robocza")]
    [InlineData(TranslationStatus.Approved, false, false, "Zatwierdzone")]
    [InlineData(TranslationStatus.Approved, true, false, "Zatwierdzone|Poprawka czeka")]
    [InlineData(TranslationStatus.Approved, false, true, "Zatwierdzone|Poprawka odrzucona")]
    [InlineData(TranslationStatus.NeedsReview, false, true, "Do ponownego sprawdzenia|Poprawka odrzucona")]
    [InlineData(TranslationStatus.NothingToTranslate, false, false, "Nie do tłumaczenia")]
    public void Render_ShouldNameWhereTheRowStands(
        TranslationStatus status, bool changeWaiting, bool sentBack, string expectedLabels)
    {
        IRenderedComponent<TranslationStatusBadges> component = Draw(status, changeWaiting, sentBack ? SentBackAt : null);

        component.FindAll(".badge").Select(badge => badge.TextContent.Trim()).ShouldBe(expectedLabels.Split('|'));
        component.FindAll(".rejected-at").Count.ShouldBe(sentBack ? 1 : 0);
    }

    [Fact]
    public void Render_ASentBackRow_ShouldShowTheDateInPolishTime()
    {
        IRenderedComponent<TranslationStatusBadges> component = Draw(TranslationStatus.Untranslated, false, SentBackAt);

        component.Find(".rejected-at").TextContent.ShouldBe("odesłano 2026-07-02 00:30 czasu polskiego");
    }

    private IRenderedComponent<TranslationStatusBadges> Draw(
        TranslationStatus status, bool changeWaiting, DateTimeOffset? rejectedAt) =>
        Render<TranslationStatusBadges>(parameters => parameters
            .Add(badges => badges.Status, status)
            .Add(badges => badges.HasChangeWaiting, changeWaiting)
            .Add(badges => badges.RejectedAt, rejectedAt));
}

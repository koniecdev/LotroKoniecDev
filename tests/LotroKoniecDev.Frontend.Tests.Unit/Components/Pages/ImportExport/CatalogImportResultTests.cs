using AngleSharp.Dom;
using LotroKoniecDev.Frontend.Components.Pages.ImportExport;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.ImportExport;

public sealed class CatalogImportResultTests : BunitContext
{
    [Fact]
    public void Render_WithSeveralKinds_ShowsTheLabelAndOneLinePerKindInTheirOrder()
    {
        // Act: a kind the website does not know keeps its raw name (ADR-0086 §7).
        IRenderedComponent<CatalogImportResult> component = RenderResult(
            [
                new CatalogKindImportSummary("Quest", Entries: 11, Slots: 25, MatchedSlots: 23, DanglingSlots: 2),
                new CatalogKindImportSummary("Deed", Entries: 12, Slots: 36, MatchedSlots: 33, DanglingSlots: 3),
                new CatalogKindImportSummary("Item", Entries: 13, Slots: 47, MatchedSlots: 43, DanglingSlots: 4),
                new CatalogKindImportSummary("NewerKind", Entries: 14, Slots: 58, MatchedSlots: 53, DanglingSlots: 5)
            ],
            []);

        // Assert
        component.Find(".status-ok").TextContent.Trim().ShouldBe("Zapisano katalog „Update 50.4”.");
        component.FindAll("thead th").Select(header => header.TextContent)
            .ShouldBe(["Rodzaj", "Wpisy", "Teksty", "Dopasowane", "Niedopasowane"]);
        component.FindAll("tbody tr").Select(row => string.Join('|', row.Children.Select(cell => cell.TextContent)))
            .ShouldBe(["Zadania|11|25|23|2", "Czyny|12|36|33|3", "Przedmioty|13|47|43|4", "NewerKind|14|58|53|5"]);
        component.FindAll(".notice-list").ShouldBeEmpty();
    }

    [Fact]
    public void Render_WithWarnings_ShowsEachOneInPolishAndTheEnglishOnlyForACodeItDoesNotKnow()
    {
        // Act
        IRenderedComponent<CatalogImportResult> component = RenderResult(
            [new CatalogKindImportSummary("Quest", 1, 1, 0, 1)],
            [
                new CatalogImportWarning(
                    CatalogImportWarningCodes.RecordWithoutName, "Known English.", "quests.xml", 2, 1879048195, []),
                new CatalogImportWarning("CatalogImport.SomethingNew", "New English.", "quests.xml", 1, 1879048195, [])
            ]);

        // Assert
        IReadOnlyList<IElement> notices = component.FindAll(".notice-list > li");
        notices.Count.ShouldBe(2);
        notices[0].TextContent.Trim().ShouldBe("quests.xml: pominięto wpisy bez nazwy. Liczba: 2, pierwsze ID: 1879048195.");
        notices[1].TextContent.ShouldContain("quests.xml: serwer przysłał uwagę, której ta strona nie zna.");
        component.FindAll("details").ShouldHaveSingleItem().QuerySelector(".problem-tech-body")!.TextContent.ShouldBe("New English.");
        component.Markup.ShouldNotContain("Known English.");
    }

    private IRenderedComponent<CatalogImportResult> RenderResult(
        IReadOnlyCollection<CatalogKindImportSummary> perKind,
        IReadOnlyCollection<CatalogImportWarning> warnings) =>
        Render<CatalogImportResult>(parameters => parameters
            .Add(result => result.Summary, new CatalogImportSummary("Update 50.4", perKind, warnings)));
}

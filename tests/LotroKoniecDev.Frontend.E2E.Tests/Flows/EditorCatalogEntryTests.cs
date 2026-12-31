using LotroKoniecDev.Frontend.E2E.Tests.Infrastructure;
using Microsoft.Playwright;
using Shouldly;

namespace LotroKoniecDev.Frontend.E2E.Tests.Flows;

/// <summary>
/// #371: a translator walks through a whole quest in the editor and comes back to the same catalog list. Only a browser
/// shows what a link to another text does to a text that was typed and not saved.
/// </summary>
public sealed class EditorCatalogEntryTests : E2ETestBase
{
    private const string LabelLineCountScript = """
        control => {
            const range = document.createRange();
            range.selectNodeContents(control);
            return new Set(Array.from(range.getClientRects(), rect => Math.round(rect.top))).size;
        }
        """;

    private static readonly LocatorWaitForOptions LongWait = new() { Timeout = 30_000 };

    private ILocator PolishField => Page.GetByLabel("Tłumaczenie polskie", new() { Exact = true });

    [Fact]
    public async Task A_quest_is_walked_text_by_text_and_the_way_back_opens_the_same_list()
    {
        // Arrange: from a filtered and sorted list to the quest, and from its first text to the editor.
        await SeedAsync();
        string listAddress = $"{Fixture.FrontendBaseUrl}/catalog?kind=Quest&search={Fixture.Catalog.WalkQuestToken}&sort=level%3Adesc";
        await Page.GotoAsync(listAddress);
        await Page.GetByRole(AriaRole.Link, new() { Name = Fixture.Catalog.WalkQuestName, Exact = true }).ClickAsync();
        await Page.GetByRole(AriaRole.Link, new() { Name = "Edytuj", Exact = true }).First.ClickAsync();
        await WaitForTheEnglishAsync("A quest");
        string previousOfTheFirstText = await StepOf("← Poprzedni tekst").EvaluateAsync<string>("step => step.tagName");

        // Act: a typed text is not saved by a link. Both rows are untranslated, so they share one tag, and a text left
        // in the field would be saved into the wrong row.
        await PolishField.FillAsync("Tekst, którego nikt nie zapisał");
        await StepOf("Następny tekst →").ClickAsync();
        await WaitForTheEnglishAsync("First goal");
        string fieldAfterTheLink = await PolishField.InputValueAsync();
        string place = await Page.Locator(".catalog-path [aria-current]").InnerTextAsync();

        await PolishField.FillAsync("Pierwszy cel");
        await PressAsync("Zapisz i następny");
        await WaitForTheEnglishAsync("First dialog");
        bool savedLine = await Page.GetByText("Poprzednie tłumaczenie zapisano.", new() { Exact = true }).IsVisibleAsync();

        await PressAsync("Następny");
        await WaitForTheEnglishAsync("Second goal");
        await StepOf("Następny nieprzetłumaczony →").ClickAsync();
        await WaitForTheEnglishAsync("A quest");
        await StepOf("Następny nieprzetłumaczony →").ClickAsync();
        await WaitForTheEnglishAsync("First dialog");
        await PressAsync("Następny");
        await WaitForTheEnglishAsync("Second goal");

        await PolishField.FillAsync("Drugi cel");
        await PressAsync("Zapisz i następny");
        await Page.GetByText("Tłumaczenie zapisano. To był ostatni tekst tego zadania.", new() { Exact = true }).WaitForAsync(LongWait);
        await Page.GetByRole(AriaRole.Link, new() { Name = "← Katalog", Exact = true }).ClickAsync();
        await Page.GetByText("Znaleziono: 1", new() { Exact = true }).WaitForAsync(LongWait);

        // Assert
        previousOfTheFirstText.ShouldBe("SPAN");
        fieldAfterTheLink.ShouldBeEmpty();
        place.ShouldBe("Krok 1: Cel");
        savedLine.ShouldBeTrue();
        Page.Url.ShouldBe(listAddress);
        CspViolations.ShouldBeEmpty();
    }

    [Theory]
    [InlineData(360)]
    [InlineData(390)]
    public async Task On_a_phone_a_long_name_breaks_and_the_two_neighbours_share_a_line(int width)
    {
        // Arrange
        await SeedAsync();
        await Page.SetViewportSizeAsync(width, 844);
        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}/catalog/Quest/{CatalogSeed.WalkQuestDid}");
        await Page.GetByRole(AriaRole.Link, new() { Name = "Edytuj", Exact = true }).Nth(1).ClickAsync();
        await WaitForTheEnglishAsync("First goal");
        await Page.WaitForFontsAsync();

        // Act
        LocatorBoundingBoxResult previous = await StepOf("← Poprzedni tekst").RequireBoundingBoxAsync();
        LocatorBoundingBoxResult next = await StepOf("Następny tekst →").RequireBoundingBoxAsync();
        int[] labelLines = await Page.Locator(".catalog-steps .btn").EvaluateAllAsync<int[]>($"steps => steps.map({LabelLineCountScript})");
        bool scrollsSideways = await Page.EvaluateAsync<bool>(
            "document.scrollingElement.scrollWidth > document.scrollingElement.clientWidth");

        // Assert
        next.Y.ShouldBe(previous.Y, 1d);
        labelLines.ShouldBe([1, 1, 1]);
        scrollsSideways.ShouldBeFalse();
    }

    public EditorCatalogEntryTests(PlaywrightStackFixture fixture) : base(fixture)
    {
    }

    private async Task SeedAsync()
    {
        await AuthActions.LoginAsync(Page, Fixture, Fixture.Admin);
        await Fixture.TranslationRows.EnsureSeededAsync(Page, Fixture.FrontendBaseUrl);
        await Fixture.Catalog.EnsureSeededAsync(Page, Fixture.FrontendBaseUrl);
    }

    /// <summary>A link, or greyed text when there is nowhere to go.</summary>
    private ILocator StepOf(string label) =>
        Page.Locator(".catalog-steps .btn", new() { HasTextString = label });

    private Task PressAsync(string button) =>
        Page.GetByRole(AriaRole.Button, new() { Name = button, Exact = true }).ClickAsync();

    /// <summary>Waits for the new page, not for a line the old page may still show: every English is its own.</summary>
    private Task WaitForTheEnglishAsync(string start) =>
        Page.Locator(".editor-source", new() { HasTextString = $"{start} of {Fixture.Catalog.WalkQuestToken}" })
            .First
            .WaitForAsync(LongWait);
}

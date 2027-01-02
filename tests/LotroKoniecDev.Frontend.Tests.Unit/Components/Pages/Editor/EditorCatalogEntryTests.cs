using AngleSharp.Dom;
using Bunit.TestDoubles;
using LotroKoniecDev.Frontend.Components.Pages.Editor;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients.TranslationSystemHttpClients;
using LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.Discovery;
using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using EditorComponent = LotroKoniecDev.Frontend.Components.Pages.Editor.Editor;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.Editor;

/// <summary>
/// What the editor draws when it was opened from a catalog entry (#371). What a press of its buttons does is in the
/// integration suite (<c>EditorCatalogEntryPostTests</c>).
/// </summary>
public sealed class EditorCatalogEntryTests : BunitContext
{
    private const int Did = 1879048439;
    private const int FileId = 620756992;
    private const long GossipId = 1002;
    private const string EntryHref = "https://tms.example/hateoas/catalog-entries/quest";
    private const string SameSourceTextHref = "https://tms.example/hateoas/translations/abc/same-source-text";

    /// <summary>The state of the catalog list, as the entry's page writes it.</summary>
    private const string CatalogState = "category=Shire&search=Bird&progress=InProgress&sort=name&page=3&pageSize=25";

    private const string EntryState = $"entry=Quest%2F1879048439&{CatalogState}";

    private static readonly Guid RowId = Guid.Parse("3f2504e0-4f89-41d3-9a0c-0305e82c3302");
    private static readonly TranslationId PreviousId = TranslationId.Create(Guid.Parse("3f2504e0-4f89-41d3-9a0c-0305e82c3301"));
    private static readonly TranslationId NextId = TranslationId.Create(Guid.Parse("3f2504e0-4f89-41d3-9a0c-0305e82c3303"));
    private static readonly TranslationId UntranslatedId = TranslationId.Create(Guid.Parse("3f2504e0-4f89-41d3-9a0c-0305e82c3304"));

    private readonly ITranslationSystemClient _client = Substitute.For<ITranslationSystemClient>();

    [Fact]
    public void Render_FromAnEntry_ShowsThePlaceOfTheTextAndLinksThatKeepTheCatalogList()
    {
        // Arrange
        StubRow(Row(Membership()));
        StubEntry(Entry());

        // Act
        IRenderedComponent<EditorComponent> component = Open(EntryState);

        // Assert
        component.FindAll(".catalog-path li").Select(TextOf)
            .ShouldBe(["Katalog", "→ Zadanie: The Bird and Baby", "→ Krok 1: Dialog"]);
        component.FindAll(".catalog-path a").Select(link => link.GetAttribute("href"))
            .ShouldBe([$"/catalog?kind=Quest&{CatalogState}", $"/catalog/Quest/1879048439?{CatalogState}"]);
        component.FindAll(".catalog-steps a").Select(link => (TextOf(link), link.GetAttribute("href"))).ShouldBe(
        [
            ("← Poprzedni tekst", $"/editor/{PreviousId.Value}?{EntryState}"),
            ("Następny tekst →", $"/editor/{NextId.Value}?{EntryState}"),
            ("Następny nieprzetłumaczony →", $"/editor/{UntranslatedId.Value}?{EntryState}")
        ]);
        component.Find(".catalog-steps").GetAttribute("aria-label").ShouldBe("Teksty zadania");
        IElement back = component.Find(".head-actions a");
        back.TextContent.ShouldBe("← Wróć do zadania");
        back.GetAttribute("href").ShouldBe($"/catalog/Quest/1879048439?{CatalogState}");
    }

    [Theory]
    [InlineData("Quest", "zadania")]
    [InlineData("Deed", "czynu")]
    [InlineData("Item", "przedmiotu")]
    [InlineData("NewerKind", "wpisu")]
    public void Render_FromAnEntryOfAnyKind_NamesTheKindInTheWayBack(string kind, string expected)
    {
        StubRow(Row(Membership() with { Kind = kind }));
        StubEntry(Entry() with { Kind = kind });

        IRenderedComponent<EditorComponent> component = Open($"entry={kind}/1879048439");

        component.Find(".head-actions a").TextContent.ShouldBe($"← Wróć do {expected}");
        component.Find(".catalog-steps").GetAttribute("aria-label").ShouldBe($"Teksty {expected}");
    }

    [Theory]
    [InlineData("Quest", "zadania")]
    [InlineData("Deed", "czynu")]
    [InlineData("Item", "przedmiotu")]
    [InlineData("NewerKind", "wpisu")]
    public void Render_WhenNeitherTheEntryNorTheNextTextCouldBeRead_NamesTheKindInBothSentences(string kind, string expected)
    {
        // Arrange
        StubRow(Row(Membership() with { Kind = kind, Links = [] }));

        // Act
        IRenderedComponent<EditorComponent> component = Open($"entry={kind}/1879048439&nextFailed=true");

        // Assert
        component.FindAll(".status-warning p").Select(line => line.TextContent).ShouldBe(
        [
            $"Nie udało się wczytać innych tekstów tego {expected}. Odśwież stronę, aby spróbować ponownie.",
            $"Nie udało się otworzyć następnego tekstu. Spróbuj jeszcze raz albo wróć do {expected}."
        ]);
    }

    [Fact]
    public void Render_WhenTheNextTextDidNotOpenAndTheEntryStillUsesThisOne_AsksToTryAgainNextToTheButtons()
    {
        // Arrange
        StubRow(Row(Membership()));
        StubEntry(Entry());

        // Act
        IRenderedComponent<EditorComponent> component = Open($"{EntryState}&nextFailed=true");

        // Assert
        component.Find(".status-warning p").TextContent
            .ShouldBe("Nie udało się otworzyć następnego tekstu. Spróbuj jeszcze raz albo wróć do zadania.");
        SaveButtonsOf(component).ShouldBe(["Zapisz", "Zapisz i następny", "Następny"]);
    }

    /// <summary>An import took the text out of the entry, so the page has no button to press again.</summary>
    [Theory]
    [InlineData("Quest", "zadania")]
    [InlineData("Deed", "czynu")]
    [InlineData("Item", "przedmiotu")]
    [InlineData("NewerKind", "wpisu")]
    public void Render_WhenTheNextTextDidNotOpenAndTheEntryNoLongerUsesThisOne_DoesNotAskToTryAgain(string kind, string expected)
    {
        // Arrange
        StubRow(Row());

        // Act
        IRenderedComponent<EditorComponent> component = Open($"entry={kind}/1879048439&nextFailed=true");

        // Assert
        component.Find(".status-warning p").TextContent
            .ShouldBe($"Nie udało się otworzyć następnego tekstu. Wróć do {expected} i wybierz go tam.");
        SaveButtonsOf(component).ShouldBe(["Zapisz"]);
    }

    /// <summary>An import made the text read-only, and the entry still uses it.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Render_WhenTheNextTextDidNotOpenAndTheRowIsReadOnly_DoesNotAskToTryAgain(bool entryLoads)
    {
        // Arrange: a read-only row still has links, only not the one that saves.
        StubRow(Row(entryLoads ? Membership() : Membership() with { Links = [] }) with
        {
            Links = [new LinkDto("https://tms.example/hateoas/translations/abc", Rels.Self, "GET")]
        });
        StubEntry(Entry(currentRow: null));

        // Act
        IRenderedComponent<EditorComponent> component = Open($"{EntryState}&nextFailed=true");

        // Assert
        SaveButtonsOf(component).ShouldBeEmpty();
        component.FindAll(".status-warning p").Select(line => line.TextContent)
            .ShouldContain("Nie udało się otworzyć następnego tekstu. Wróć do zadania i wybierz go tam.");
    }

    [Theory]
    [InlineData("ObjectiveProgress", "Komunikat o postępie")]
    [InlineData("Other", "Inny tekst")]
    [InlineData("EndDialog", "Kwestia przy wyjściu z instancji")]
    [InlineData("CompletionComment", "Komentarz po ukończeniu zadania")]
    public void Render_ATextOfNoStep_NamesOnlyItsType(string role, string expected)
    {
        StubRow(Row(Membership(role, step: null)));
        StubEntry(Entry());

        IRenderedComponent<EditorComponent> component = Open(EntryState);

        component.Find(".catalog-path [aria-current]").TextContent.ShouldBe(expected);
    }

    [Fact]
    public void Render_FromAnEntry_OffersTheButtonsThatGoOnWithTheShownText()
    {
        StubRow(Row(Membership()));
        StubEntry(Entry());

        IRenderedComponent<EditorComponent> component = Open(EntryState);

        SaveButtonsOf(component).ShouldBe(["Zapisz", "Zapisz i następny", "Następny"]);
        component.Find("input[name=ShownTextField]").GetAttribute("value").ShouldBe("Cześć.");
    }

    [Fact]
    public void Render_TheOnlyTextOfAnEntry_GreysEveryStepAndKeepsTheirPlaces()
    {
        // Arrange
        StubRow(Row(Membership()));
        StubEntry(Entry() with { Slots = [Slot(GossipId, TranslationId.Create(RowId))] });

        // Act
        IRenderedComponent<EditorComponent> component = Open(EntryState);

        // Assert
        component.FindAll(".catalog-steps a").ShouldBeEmpty();
        component.FindAll(".catalog-steps span.is-disabled[aria-disabled=true]").Select(TextOf)
            .ShouldBe(["← Poprzedni tekst", "Następny tekst →", "Następny nieprzetłumaczony →"]);
    }

    [Fact]
    public void Render_WhenTheEntryCannotBeRead_KeepsThePlaceAndTheButtonsAndSaysWhatIsMissing()
    {
        // Arrange
        StubRow(Row(Membership()));
        _client
            .GetApiResultAsync<CatalogEntryDetailResponse>(EntryHref, Arg.Any<CancellationToken>())
            .Returns(ApiResult.Failure<CatalogEntryDetailResponse>(new() { Status = 503 }));

        // Act
        IRenderedComponent<EditorComponent> component = Open(EntryState);

        // Assert
        component.Find(".catalog-path [aria-current]").TextContent.ShouldBe("Krok 1: Dialog");
        component.FindAll(".catalog-steps").ShouldBeEmpty();
        component.Find(".catalog-steps-unavailable p").TextContent
            .ShouldBe("Nie udało się wczytać innych tekstów tego zadania. Odśwież stronę, aby spróbować ponownie.");
        SaveButtonsOf(component).ShouldBe(["Zapisz", "Zapisz i następny", "Następny"]);
    }

    [Fact]
    public void Render_WhenTheMembershipHasNoLink_AsksForNoEntryAndSaysWhatIsMissing()
    {
        // Arrange
        StubRow(Row(Membership() with { Links = [] }));

        // Act
        IRenderedComponent<EditorComponent> component = Open(EntryState);

        // Assert
        component.Find(".catalog-path [aria-current]").TextContent.ShouldBe("Krok 1: Dialog");
        component.FindAll(".catalog-steps").ShouldBeEmpty();
        component.Find(".catalog-steps-unavailable p").TextContent
            .ShouldBe("Nie udało się wczytać innych tekstów tego zadania. Odśwież stronę, aby spróbować ponownie.");
        SaveButtonsOf(component).ShouldBe(["Zapisz", "Zapisz i następny", "Następny"]);
        _client.ReceivedCalls().ShouldNotContain(call => call.GetArguments()[0]!.ToString()!.Contains("catalog-entries"));
    }

    [Fact]
    public void Render_WhenAnImportTookTheTextOutOfTheEntryBetweenTheReads_NeverCallsItTheLastText()
    {
        // Arrange
        StubRow(Row(Membership()));
        StubEntry(Entry() with { Slots = [Slot(GossipId - 1, PreviousId)] });

        // Act
        IRenderedComponent<EditorComponent> component = Open(EntryState);

        // Assert
        component.Find(".catalog-path [aria-current]").TextContent.ShouldBe("Krok 1: Dialog");
        component.FindAll(".catalog-steps").ShouldBeEmpty();
        component.Find(".catalog-steps-unavailable p").TextContent
            .ShouldBe("Nie udało się wczytać innych tekstów tego zadania. Odśwież stronę, aby spróbować ponownie.");
        SaveButtonsOf(component).ShouldBe(["Zapisz", "Zapisz i następny", "Następny"]);
    }

    [Fact]
    public void Render_ARowThatIsReadOnly_KeepsThePlaceAndTheStepsAndHasNoButtons()
    {
        // Arrange: a removed text is still named by the entry, and its slot has no live row.
        StubRow(Row(Membership()) with { Links = [] });
        StubEntry(Entry(currentRow: null));

        // Act
        IRenderedComponent<EditorComponent> component = Open(EntryState);

        // Assert
        component.FindAll(".catalog-steps a").Count.ShouldBe(3);
        SaveButtonsOf(component).ShouldBeEmpty();
    }

    [Fact]
    public void Render_WhenTheEntryDoesNotUseTheText_KeepsOnlyTheWayBack()
    {
        // Arrange: a row opened with „Otwórz”, or an address someone changed.
        StubRow(Row(Membership() with { Did = 5 }));

        // Act
        IRenderedComponent<EditorComponent> component = Open(EntryState);

        // Assert
        component.Find(".head-actions a").GetAttribute("href").ShouldBe($"/catalog/Quest/1879048439?{CatalogState}");
        component.FindAll(".catalog-trail, .catalog-steps-unavailable").ShouldBeEmpty();
        SaveButtonsOf(component).ShouldBe(["Zapisz"]);
    }

    /// <summary>With no path on the page, the panel is the only part that names the place of the text.</summary>
    [Fact]
    public void Render_WhenTheEntryDoesNotUseTheText_ShowsThePanelWithItsOnePlace()
    {
        // Arrange
        StubRow(Row(Membership() with { Did = 5, Name = "Another Quest" }));

        // Act
        IRenderedComponent<EditorComponent> component = Open(EntryState);

        // Assert
        PlacesOf(component).ShouldBe(["Zadanie: Another Quest → Krok 1: Dialog"]);
        component.Find(".catalog-places a").GetAttribute("href").ShouldBe("/catalog/Quest/5");
    }

    [Fact]
    public void Render_WhenTheRowDoesNotLoad_KeepsTheWayBackToTheEntry()
    {
        // Arrange
        _client
            .GetApiResultAsync<TranslationDetailResponse>(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Failure<TranslationDetailResponse>(new() { Title = "Nie znaleziono." }));

        // Act
        IRenderedComponent<EditorComponent> component = Open($"{EntryState}&nextFailed=true");

        // Assert
        component.Find(".head-actions a").GetAttribute("href").ShouldBe($"/catalog/Quest/1879048439?{CatalogState}");
        component.Find(".status-warning p").TextContent
            .ShouldBe("Nie udało się otworzyć następnego tekstu. Wróć do zadania i wybierz go tam.");
        component.Find(".error-message").TextContent.ShouldContain("Nie znaleziono.");
    }

    /// <summary>
    /// The page and the search of the address are the catalog's here, so the list's reader must not take them, and a
    /// place of the list has no meaning.
    /// </summary>
    [Fact]
    public void Render_FromAnEntryWithAPlaceOfTheList_IgnoresThePlace()
    {
        StubRow(Row(Membership() with { Did = 5 }));

        IRenderedComponent<EditorComponent> component = Open($"{EntryState}&place=azoxOjI");

        SaveButtonsOf(component).ShouldBe(["Zapisz"]);
    }

    [Theory]
    [InlineData("entry=..%2F1879048439")]
    [InlineData("entry=%2F1879048439")]
    [InlineData("entry=Quest")]
    [InlineData("entry=Quest%2F-1")]
    public void Render_WithAnEntryItCannotRead_IsTheEditorOfTheTranslationList(string entry)
    {
        // Arrange
        const string listState = "page=2&search=axe&pageSize=25";
        StubRow(Row(Membership()));

        // Act
        string withoutAnEntry = Open($"{listState}&place=azoxOjI").Markup;
        IRenderedComponent<EditorComponent> component = Open($"{listState}&place=azoxOjI&{entry}");

        // Assert
        component.MarkupMatches(withoutAnEntry);
        component.Find(".head-actions a").GetAttribute("href").ShouldBe($"/translations?{listState}");
    }

    [Fact]
    public void Render_FromTheTranslationList_ShowsThePanelAndAsksForNoEntry()
    {
        // Arrange
        StubRow(Row(Membership()));

        // Act
        IRenderedComponent<EditorComponent> component = Open("page=2&place=azoxOjI");

        // Assert
        PlacesOf(component).ShouldBe(["Zadanie: The Bird and Baby → Krok 1: Dialog"]);
        component.Find(".catalog-places a").GetAttribute("href").ShouldBe("/catalog/Quest/1879048439");
        component.FindAll(".catalog-trail, .catalog-steps-unavailable").ShouldBeEmpty();
        _client.ReceivedCalls().ShouldNotContain(call => call.GetArguments()[0]!.ToString()!.Contains("catalog-entries"));
    }

    [Theory]
    [InlineData("")]
    [InlineData(EntryState)]
    public void Render_ATextOfNoEntry_HasNoPanel(string query)
    {
        StubRow(Row());

        IRenderedComponent<EditorComponent> component = Open(query);

        component.FindAll(".catalog-places").ShouldBeEmpty();
    }

    [Fact]
    public void Render_FromTheOnlyEntryOfTheText_LeavesThePanelOutBecauseThePathNamesTheOnePlace()
    {
        StubRow(Row(Membership()));
        StubEntry(Entry());

        IRenderedComponent<EditorComponent> component = Open(EntryState);

        component.FindAll(".catalog-places").ShouldBeEmpty();
    }

    [Fact]
    public void Render_ATextWithMorePlaces_ListsEachEntryOnceAndOnlyTheOpenedOneKeepsTheList()
    {
        // Arrange: the entry the editor was opened from uses the text twice, and a deed uses it too.
        StubRow(Row(
            Membership() with { Did = 5, Kind = "Deed", Name = "Stout-axe Lore", Role = "LoreInfo", ObjectiveIndex = null },
            Membership(),
            Membership(step: 3)));
        StubEntry(Entry());

        // Act
        IRenderedComponent<EditorComponent> component = Open(EntryState);

        // Assert
        PlacesOf(component).ShouldBe(
        [
            "Czyn: Stout-axe Lore → Tekst fabularny",
            "Zadanie: The Bird and Baby → Krok 1: Dialog, Krok 3: Dialog"
        ]);
        component.FindAll(".catalog-places a").Select(link => link.GetAttribute("href"))
            .ShouldBe(["/catalog/Deed/5", $"/catalog/Quest/1879048439?{CatalogState}"]);
        component.Find(".catalog-path [aria-current]").TextContent.ShouldBe("Krok 1: Dialog");
    }

    [Theory]
    [InlineData(Did, "Zadanie: The Bird and Baby → Krok 1: Dialog, Krok 3: Dialog")]
    [InlineData(5, "Zadanie: The Bird and Baby → Krok 1: Dialog|Zadanie: The Bird and Baby → Krok 3: Dialog")]
    public void Render_ATextWithOneMorePlaceThanThePathNames_ShowsThePanelWithBoth(int otherDid, string expected)
    {
        // Arrange
        StubRow(Row(Membership(), Membership(step: 3) with { Did = otherDid }));
        StubEntry(Entry());

        // Act
        IRenderedComponent<EditorComponent> component = Open(EntryState);

        // Assert
        PlacesOf(component).ShouldBe(expected.Split('|'));
    }

    /// <summary>One description of an item stands in 171 items (#374).</summary>
    [Theory]
    [InlineData(10, null)]
    [InlineData(11, "Pokaż pozostałe (1)")]
    [InlineData(171, "Pokaż pozostałe (161)")]
    public void Render_ATextOfManyItems_FoldsTheEntriesAfterTheTenthOne(int items, string? expectedFold)
    {
        // Arrange: the first item uses the text twice, and only entries count.
        CatalogEntryMembershipResponse[] places =
        [
            .. Enumerable.Range(1, items).Select(did =>
                new CatalogEntryMembershipResponse(did, "Item", $"Letter {did}", "description", ObjectiveIndex: null))
        ];
        StubRow(Row([places[0] with { Role = "label" }, .. places]));

        // Act
        IRenderedComponent<EditorComponent> component = Open("");

        // Assert
        component.FindAll(".panel-body > .catalog-place-list li").Count.ShouldBe(10);
        component.FindAll(".catalog-places summary").Select(TextOf).ShouldBe(expectedFold is null ? [] : [expectedFold]);
        component.FindAll(".catalog-places details[open]").ShouldBeEmpty();
        component.FindAll(".catalog-places a").Select(link => link.GetAttribute("href"))
            .ShouldBe(Enumerable.Range(1, items).Select(did => $"/catalog/Item/{did}"));
        PlacesOf(component)[0].ShouldBe("Przedmiot: Letter 1 → Opis efektu, Opis");
    }

    /// <summary>Two kinds can share a DID (ADR-0086 §3).</summary>
    [Fact]
    public void Render_ATextOfAQuestAndADeedWithTheSameNumber_ListsThemAsTwoEntries()
    {
        // Arrange
        StubRow(Row(
            Membership(),
            Membership() with { Kind = "Deed", Name = "Stout-axe Lore", Role = "LoreInfo", ObjectiveIndex = null }));

        // Act
        IRenderedComponent<EditorComponent> component = Open("");

        // Assert
        PlacesOf(component).ShouldBe(
        [
            "Zadanie: The Bird and Baby → Krok 1: Dialog",
            "Czyn: Stout-axe Lore → Tekst fabularny"
        ]);
        component.FindAll(".catalog-places a").Select(link => link.GetAttribute("href"))
            .ShouldBe(["/catalog/Quest/1879048439", "/catalog/Deed/1879048439"]);
    }

    [Fact]
    public void Render_ThePanel_StandsBetweenTheTextsAndTheOtherRows()
    {
        // Arrange
        StubRow(Row(Membership()) with
        {
            Links = [new LinkDto(SameSourceTextHref, Rels.SameSourceText, "GET")]
        });
        StubSameSourceText();

        // Act
        IRenderedComponent<EditorComponent> component = Open("");

        // Assert
        IElement panel = component.Find(".catalog-places");
        panel.PreviousElementSibling.ShouldNotBeNull().ClassList.ShouldContain("editor-grid");
        panel.NextElementSibling.ShouldNotBeNull().ClassList.ShouldContain("same-source");
    }

    [Fact]
    public void Render_TheOtherRowsOfAnEntryEditor_KeepTheWayBackToTheEntry()
    {
        // Arrange
        StubRow(Row(Membership()) with
        {
            Links = [new LinkDto(SameSourceTextHref, Rels.SameSourceText, "GET")]
        });
        StubEntry(Entry());
        StubSameSourceText();

        // Act
        IRenderedComponent<EditorComponent> component = Open(EntryState);

        // Assert
        component.Find(".same-source .col-actions a").GetAttribute("href").ShouldBe($"/editor/{NextId.Value}?{EntryState}");
    }

    public EditorCatalogEntryTests()
    {
        Services.AddAntiforgery();
        Services.AddSingleton(_client);
        Services.AddSingleton(StubDiscoveryCache.AdvertisingGet(Rels.Translations));
        Services.AddScoped<TranslationEditorLoader>();
    }

    private IRenderedComponent<EditorComponent> Open(string query)
    {
        ((BunitNavigationManager)Services.GetRequiredService<NavigationManager>()).NavigateTo($"/editor/{RowId}?{query}");
        return Render<EditorComponent>(parameters => parameters.Add(component => component.Id, RowId));
    }

    private void StubRow(TranslationDetailResponse row) =>
        _client
            .GetApiResultAsync<TranslationDetailResponse>(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Success(row));

    /// <summary>Only the membership's own href answers, so a drawn step proves the editor followed it.</summary>
    private void StubEntry(CatalogEntryDetailResponse entry) =>
        _client
            .GetApiResultAsync<CatalogEntryDetailResponse>(EntryHref, Arg.Any<CancellationToken>())
            .Returns(ApiResult.Success(entry));

    private void StubSameSourceText() =>
        _client
            .GetApiResultAsync<SameSourceTextTranslationsResponse>(SameSourceTextHref, Arg.Any<CancellationToken>())
            .Returns(ApiResult.Success(new SameSourceTextTranslationsResponse(
                [new SameSourceTextItemResponse(NextId, FileId, GossipId + 1, null, TranslationStatus.Untranslated, null)],
                TotalCount: 1,
                HasConflictingTranslations: false)));

    private static string[] SaveButtonsOf(IRenderedComponent<EditorComponent> component) =>
        [.. component.FindAll(".editor-save-actions button").Select(TextOf)];

    private static string[] PlacesOf(IRenderedComponent<EditorComponent> component) =>
        [.. component.FindAll(".catalog-place-list li").Select(TextOf)];

    private static string TextOf(IElement element) =>
        string.Join(' ', element.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));

    private static CatalogEntryMembershipResponse Membership(string role = "ObjectiveDialog", int? step = 1) =>
        new(Did, "Quest", "The Bird and Baby", role, step) { Links = [new LinkDto(EntryHref, Rels.CatalogEntry, "GET")] };

    /// <summary>The previous text, the current one, a translated one and an untranslated one.</summary>
    private static CatalogEntryDetailResponse Entry() => Entry(TranslationId.Create(RowId));

    private static CatalogEntryDetailResponse Entry(TranslationId? currentRow) =>
        new(Did, "Quest", "The Bird and Baby", "Shire", 7, new CatalogEntryProgressResponse(4, 0, 2, 0, 2, 0),
        [
            Slot(GossipId - 1, PreviousId, TranslationStatus.Draft),
            Slot(GossipId, currentRow),
            Slot(GossipId + 1, NextId, TranslationStatus.Draft),
            Slot(GossipId + 2, UntranslatedId)
        ]);

    private static CatalogTextSlotResponse Slot(
        long gossipId,
        TranslationId? row,
        TranslationStatus status = TranslationStatus.Untranslated) =>
        new((int)gossipId, "ObjectiveDialog", 1, FileId, gossipId, row is not { } id
            ? null
            : new TranslationListItemResponse(id, FileId, gossipId, "Hello.", null, status, null, DateTimeOffset.UnixEpoch)
            {
                Links = [new LinkDto($"https://tms.example/hateoas/translations/{gossipId}", Rels.Upsert, "PUT")]
            });

    private static TranslationDetailResponse Row(params CatalogEntryMembershipResponse[] memberships) =>
        new(
            TranslationId.Create(RowId),
            FileId,
            GossipId,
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
            Links = [new LinkDto("https://tms.example/hateoas/translations/abc", Rels.Upsert, "PUT")],
            Memberships = memberships
        };
}

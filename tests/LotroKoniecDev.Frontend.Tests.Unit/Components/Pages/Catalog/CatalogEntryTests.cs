using System.Globalization;
using System.Reflection;
using AngleSharp.Dom;
using LotroKoniecDev.Frontend.Components.Pages.Catalog;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients.TranslationSystemHttpClients;
using LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.Discovery;
using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using CatalogEntryComponent = LotroKoniecDev.Frontend.Components.Pages.Catalog.CatalogEntry;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.Catalog;

/// <summary>
/// What the page of one entry draws from the API's answer. bUnit binds no posted form, so what a press of its
/// buttons does is in the integration suite (<c>CatalogEntryFormPostTests</c>).
/// </summary>
public sealed class CatalogEntryTests : BunitContext
{
    private const int Did = 1879048439;
    private const int FileId = 620756992;
    private const string EntryAddress = "/catalog/Quest/1879048439";

    private static readonly DateTimeOffset ChangedAt = new DateTimeOffset(2026, 12, 30, 9, 15, 7, TimeSpan.Zero).AddTicks(1234560);

    private readonly ITranslationSystemClient _client = Substitute.For<ITranslationSystemClient>();

    [Fact]
    public void Page_IsOnlyForSignedInPeople()
    {
        typeof(CatalogEntryComponent).GetCustomAttribute<AuthorizeAttribute>().ShouldNotBeNull().Policy.ShouldBeNull();
        typeof(CatalogEntryComponent).GetCustomAttribute<AllowAnonymousAttribute>().ShouldBeNull();
    }

    /// <summary>A streamed page has sent its 200 before it knows that the entry does not exist.</summary>
    [Fact]
    public void Page_IsNotStreamed()
    {
        typeof(CatalogEntryComponent).GetCustomAttribute<StreamRenderingAttribute>().ShouldBeNull();
    }

    [Fact]
    public void Render_AnEntry_ShowsItsNameKindCategoryLevelAndProgress()
    {
        // Arrange
        StubEntry(Entry(Text("Name", Row("The Bird and Baby"))) with
        {
            Level = -1,
            Progress = new CatalogEntryProgressResponse(47, 12, 3, 1, 31, 2)
        });

        // Act
        IRenderedComponent<CatalogEntryComponent> component = Open();

        // Assert
        component.Find("h1").TextContent.ShouldBe("The Bird and Baby");
        component.FindAll(".results-meta .count").Select(fact => fact.TextContent)
            .ShouldBe(["Rodzaj: Zadanie", "Kategoria: Shire", "Poziom: poziom postaci"]);
        component.Find("[role=progressbar]").GetAttribute("aria-valuenow").ShouldBe("26");
        IElement back = component.Find(".head-actions a");
        back.TextContent.ShouldBe("← Katalog");
        back.GetAttribute("href").ShouldBe("/catalog?kind=Quest");
    }

    [Fact]
    public void Render_ADeedWithNoCategory_GoesBackToTheDeedsAndShowsADash()
    {
        // Arrange
        StubEntry(Entry(Text("Name", Row("Stout-axe Lore"))) with { Kind = "Deed", Category = null });

        // Act
        IRenderedComponent<CatalogEntryComponent> component = Open("deed");

        // Assert
        component.Find(".head-actions a").GetAttribute("href").ShouldBe("/catalog?kind=Deed");
        component.FindAll(".results-meta .count").Select(fact => fact.TextContent)
            .ShouldBe(["Rodzaj: Czyn", "Kategoria: —", "Poziom: 7"]);
    }

    [Fact]
    public void Render_TheWayBackToTheList_CarriesTheStoredKindWhateverTheAddressSays()
    {
        // Arrange: a kind this website does not know, because for one it knows the list has its own spelling.
        StubEntry(Entry(Text("Name", Row("Pipe-weed"))) with { Kind = "NewerKind" });

        // Act
        IRenderedComponent<CatalogEntryComponent> component = Open("newerkind");

        // Assert
        component.Find(".head-actions a").GetAttribute("href").ShouldBe("/catalog?kind=NewerKind");
    }

    [Fact]
    public void Render_TheTexts_StandUnderAHeadingPerStepWithTheirTypeEnglishPolishStatusAndAuthor()
    {
        // Arrange
        StubEntry(Entry(
            Text("Name", Row("The Bird and Baby", "Ptak i Dziecię", TranslationStatus.Draft, author: "Frodo")),
            Text("ObjectiveDialog", Row("Welcome!"), step: 1)));

        // Act
        IRenderedComponent<CatalogEntryComponent> component = Open();

        // Assert
        component.FindAll("tbody").Select(section => section.QuerySelector("th[scope=rowgroup]")!.TextContent)
            .ShouldBe(["Ogólne", "Krok 1"]);
        CellsOf(component, "The Bird and Baby")
            .ShouldBe(["Nazwa", "The Bird and Baby", "Ptak i Dziecię", "Wersja robocza", "Frodo", "Edytuj"]);
        CellsOf(component, "Welcome!").ShouldBe(["Dialog", "Welcome!", "—", "Nieprzetłumaczone", "—", "Edytuj"]);
    }

    [Fact]
    public void Render_AnApprovedTextWithAWaitingCorrection_ShowsTheCorrectionAndItsAuthor()
    {
        // Arrange: an approve sends the correction, so that is the text the admin must read (spec 0014).
        TranslationListItemResponse row = Row("Welcome!", "Witaj!", TranslationStatus.Approved, author: "Frodo") with
        {
            ProposalToApprove = Proposal("Witajcie!", "Sam")
        };
        StubEntry(ForAdmin(Entry(Text("ObjectiveDialog", row))));

        // Act
        IRenderedComponent<CatalogEntryComponent> component = Open();

        // Assert
        CellsOf(component, "Welcome!")
            .ShouldBe(["", "Dialog", "Welcome!", "Witajcie!", "ZatwierdzonePoprawka czeka", "Sam", "Edytuj"]);
        component.Find("tbody input[type=checkbox]").GetAttribute("value")
            .ShouldBe(row.ProposalToApprove!.Id.Value.ToString());
    }

    [Fact]
    public void Render_TheEditorLink_CarriesTheStoredKindWhateverTheAddressSays()
    {
        // Arrange
        TranslationListItemResponse row = Row("Welcome!");
        StubEntry(Entry(Text("ObjectiveDialog", row)));

        // Act
        IRenderedComponent<CatalogEntryComponent> component = Open("quest");

        // Assert
        component.Find("tbody a").GetAttribute("href").ShouldBe($"/editor/{row.Id.Value}?entry=Quest%2F1879048439");
    }

    [Fact]
    public void Render_ARowTheCallerMayNotSave_HasNoEditorLink()
    {
        StubEntry(Entry(Text("ObjectiveDialog", Row("Welcome!") with { Links = [] })));

        IRenderedComponent<CatalogEntryComponent> component = Open();

        component.FindAll("tbody a").ShouldBeEmpty();
    }

    [Fact]
    public void Render_ATextWeDoNotHave_IsGreyedAndSaysWhyWithNoLinkAndNoBox()
    {
        // Arrange
        StubEntry(ForAdmin(Entry(
            Text("Description", row: null),
            Text("Name", Row("The Bird and Baby", "Ptak i Dziecię", TranslationStatus.Draft, canApprove: true)))));

        // Act
        IRenderedComponent<CatalogEntryComponent> component = Open();

        // Assert
        IElement missing = component.Find("tr.row-missing");
        missing.QuerySelectorAll("td").Select(cell => cell.TextContent.Trim())
            .ShouldBe(["", "Opis", "Tego tekstu nie ma w naszym eksporcie z gry."]);
        missing.QuerySelectorAll("a, input").ShouldBeEmpty();
        ColumnsOf(missing).ShouldBe(component.FindAll("thead th").Count);
    }

    [Fact]
    public void Render_ATextWeDoNotHaveForATranslator_FillsTheRow()
    {
        StubEntry(Entry(Text("Description", row: null)));

        IRenderedComponent<CatalogEntryComponent> component = Open();

        ColumnsOf(component.Find("tr.row-missing")).ShouldBe(component.FindAll("thead th").Count);
        ColumnsOf(component.Find("tr.section-row")).ShouldBe(component.FindAll("thead th").Count);
    }

    [Fact]
    public void Render_ASectionHeadingForTheAdmin_FillsTheRow()
    {
        // Arrange: the admin's table has one more column, the one with the boxes.
        StubEntry(ForAdmin(Entry(Text("Name", Row("One", "Jeden", TranslationStatus.Draft, canApprove: true)))));

        // Act
        IRenderedComponent<CatalogEntryComponent> component = Open();

        // Assert
        ColumnsOf(component.Find("tr.section-row")).ShouldBe(component.FindAll("thead th").Count);
    }

    [Fact]
    public void Render_TextsWithNothingToTranslate_AreFoldedAtTheEndWithTheirNumber()
    {
        // Arrange
        StubEntry(Entry(
            Text("Name", Row("The Bird and Baby")),
            Text("Other", Row("TEST: do not use", status: TranslationStatus.NothingToTranslate) with { Links = [] }),
            Text("Other", Row("...", status: TranslationStatus.NothingToTranslate) with { Links = [] })));

        // Act
        IRenderedComponent<CatalogEntryComponent> component = Open();

        // Assert
        IElement folded = component.Find("details");
        folded.HasAttribute("open").ShouldBeFalse();
        folded.QuerySelector("summary")!.TextContent.ShouldBe("Nie do tłumaczenia (2)");
        folded.QuerySelectorAll("tbody tr").Select(row => string.Join('|', row.QuerySelectorAll("td").Select(cell => cell.TextContent)))
            .ShouldBe(["Inny tekst|TEST: do not use", "Inny tekst|..."]);
        component.FindAll("th[scope=rowgroup]").Select(heading => heading.TextContent).ShouldBe(["Ogólne"]);
    }

    [Fact]
    public void Render_AnEntryWithNothingToTranslate_ShowsNoTableButTheFoldedOne()
    {
        // Arrange
        StubEntry(ForAdmin(Entry(Text("Name", Row("TEST", status: TranslationStatus.NothingToTranslate) with { Links = [] })) with
        {
            Progress = new CatalogEntryProgressResponse(0, 0, 0, 0, 0, 0)
        }));

        // Act
        IRenderedComponent<CatalogEntryComponent> component = Open();

        // Assert
        component.Find(".entry-progress").TextContent.Trim().ShouldBe("Brak tekstów do tłumaczenia");
        component.FindAll("table").ShouldHaveSingleItem().Closest("details").ShouldNotBeNull();
        component.Find("form[method=post]").HasAttribute("hidden").ShouldBeTrue();
        component.FindAll("button[type=submit]").ShouldBeEmpty();
    }

    [Fact]
    public void Render_ForATranslator_HasNoFormNoBoxAndNoButton()
    {
        // Arrange: a row that waits for the admin, and an entry with no `bulk-approve` link.
        StubEntry(Entry(Text("Name", Row("The Bird and Baby", "Ptak i Dziecię", TranslationStatus.Draft) with
        {
            ProposalToApprove = Proposal("Ptak i Dziecię", "Frodo") with { Links = [] }
        })));

        // Act
        IRenderedComponent<CatalogEntryComponent> component = Open();

        // Assert
        component.FindAll("form, input, button, .col-check").ShouldBeEmpty();
        CellsOf(component, "The Bird and Baby")
            .ShouldBe(["Nazwa", "The Bird and Baby", "Ptak i Dziecię", "Wersja robocza", "Frodo", "Edytuj"]);
    }

    [Fact]
    public void Render_ForTheAdmin_DrawsAnUntickedBoxWithTheProposalAndTheTimeOfEveryTextToApprove()
    {
        // Arrange
        TranslationListItemResponse draft = Row("One", "Jeden", TranslationStatus.Draft, canApprove: true);
        TranslationListItemResponse recheck = Row("Two", "Dwa", TranslationStatus.NeedsReview, canApprove: true);
        TranslationListItemResponse approved = Row("Three", "Trzy", TranslationStatus.Approved);
        StubEntry(ForAdmin(Entry(Text("Name", draft), Text("Description", recheck), Text("Bestowal", approved))));

        // Act
        IRenderedComponent<CatalogEntryComponent> component = Open();

        // Assert
        IReadOnlyList<IElement> boxes = component.FindAll("tbody input[type=checkbox]");
        boxes.Select(box => (box.GetAttribute("name"), box.GetAttribute("value"), box.HasAttribute("checked"))).ShouldBe(
        [
            ($"TickedProposals[{draft.Id.Value}]", draft.ProposalToApprove!.Id.Value.ToString(), false),
            ($"TickedProposals[{recheck.Id.Value}]", recheck.ProposalToApprove!.Id.Value.ToString(), false)
        ]);
        component.FindAll("tbody input[type=hidden]").Select(field => (field.GetAttribute("name"), field.GetAttribute("value"))).ShouldBe(
        [
            ($"ShownChangeTimes[{draft.Id.Value}]", "2026-12-30T09:15:07.1234560+00:00"),
            ($"ShownChangeTimes[{recheck.Id.Value}]", "2026-12-30T09:15:07.1234560+00:00")
        ]);
    }

    [Fact]
    public void Render_ForTheAdmin_PutsTheButtonThatWritesNothingFirstAndCountsOnlyTheReadyTexts()
    {
        // Arrange
        StubEntry(ForAdmin(Entry(
            Text("Name", Row("One", "Jeden", TranslationStatus.Draft, canApprove: true)),
            Text("Description", Row("Two", "Dwa", TranslationStatus.NeedsReview, canApprove: true)),
            Text("Bestowal", Row("Three", "Trzy", TranslationStatus.Approved, canApprove: true)))));

        // Act
        IRenderedComponent<CatalogEntryComponent> component = Open();

        // Assert: Enter presses the first submit button of a form.
        component.FindAll("form button[type=submit]").Select(button => (button.TextContent, button.GetAttribute("name")))
            .ShouldBe([("Zaznacz gotowe (2)", "ApproveAction"), ("Zatwierdź zaznaczone", null)]);
    }

    [Fact]
    public void Render_TheApproveForm_PostsToTheCleanAddressAndLetsTheBrowserRestoreNoTick()
    {
        // Arrange
        StubEntry(ForAdmin(Entry(Text("Name", Row("One", "Jeden", TranslationStatus.Draft, canApprove: true)))));

        // Act
        IRenderedComponent<CatalogEntryComponent> component = Open("quest", "?approved=3&skipped=1");

        // Assert
        IElement form = component.Find("form[method=post]");
        form.GetAttribute("action").ShouldBe(EntryAddress);
        form.GetAttribute("autocomplete").ShouldBe("off");
    }

    [Fact]
    public void Render_WithOnlyTextsToCheckAgain_OffersNoButtonToTickReadyOnes()
    {
        StubEntry(ForAdmin(Entry(Text("Name", Row("Two", "Dwa", TranslationStatus.NeedsReview, canApprove: true)))));

        IRenderedComponent<CatalogEntryComponent> component = Open();

        component.FindAll("form button").ShouldHaveSingleItem().TextContent.ShouldBe("Zatwierdź zaznaczone");
    }

    [Fact]
    public void Render_ForTheAdminWithNothingToApprove_KeepsTheFormWithNoButtons()
    {
        // Arrange: a second press after everything is approved must still find its form (#1122).
        StubEntry(ForAdmin(Entry(Text("Name", Row("Three", "Trzy", TranslationStatus.Approved)))));

        // Act
        IRenderedComponent<CatalogEntryComponent> component = Open();

        // Assert
        component.FindAll("form[method=post]").ShouldHaveSingleItem().HasAttribute("hidden").ShouldBeFalse();
        component.FindAll("form button, form input[type=checkbox]").ShouldBeEmpty();
    }

    [Fact]
    public void Render_AProposalWithNoApproveLink_HasNoBoxAndNoButton()
    {
        // Arrange: the link of the proposal decides, not that there is a proposal (ADR-0040).
        TranslationListItemResponse row = Row("One", "Jeden", TranslationStatus.Draft) with
        {
            ProposalToApprove = Proposal("Jeden", "Frodo") with { Links = [] }
        };
        StubEntry(ForAdmin(Entry(Text("Name", row))));

        // Act
        IRenderedComponent<CatalogEntryComponent> component = Open();

        // Assert
        component.FindAll("form button, form input[type=checkbox]").ShouldBeEmpty();
    }

    [Fact]
    public void Render_ARowTheEntryUsesTwice_IsShownTwiceWithOneBox()
    {
        // Arrange
        TranslationListItemResponse row = Row("Bilbo", "Bilbo", TranslationStatus.Draft, canApprove: true);
        StubEntry(ForAdmin(Entry(Text("Objective", row, step: 1), Text("Objective", row, step: 2))));

        // Act
        IRenderedComponent<CatalogEntryComponent> component = Open();

        // Assert
        component.FindAll("tbody tr:not(.section-row)").Count.ShouldBe(2);
        component.FindAll("tbody input[type=checkbox]").ShouldHaveSingleItem();
        component.FindAll("tbody input[type=hidden]").ShouldHaveSingleItem();
        component.Find("form button").TextContent.ShouldBe("Zaznacz gotowe (1)");
    }

    [Fact]
    public async Task Submit_WithNoTick_AsksForOneAndSendsNothing()
    {
        // Arrange
        StubEntry(ForAdmin(Entry(Text("Name", Row("One", "Jeden", TranslationStatus.Draft, canApprove: true)))));
        IRenderedComponent<CatalogEntryComponent> component = Open(query: "?approved=3&skipped=0");

        // Act
        await component.Find("form[method=post]").SubmitAsync();

        // Assert
        component.FindAll(".status-message").ShouldHaveSingleItem()
            .TextContent.Trim().ShouldBe("Zaznacz co najmniej jeden tekst do zatwierdzenia.");
        await _client.DidNotReceive().PostApiResultAsync<BulkApproveTranslationsResponse>(
            Arg.Any<string>(), Arg.Any<object>(), Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData("?approved=143&skipped=2", ".status-success", "Zatwierdzono 143 tłumaczenia. Pominięto 2.")]
    [InlineData("?approved=1&skipped=0", ".status-success", "Zatwierdzono 1 tłumaczenie.")]
    [InlineData("?approved=0&skipped=5", ".status-warning", "Nie zatwierdzono żadnego tłumaczenia. Pominięto 5.")]
    [InlineData("?approved=4", ".status-success", "Zatwierdzono 4 tłumaczenia.")]
    public void Render_AfterAnApprove_ShowsTheCounts(string query, string box, string expected)
    {
        StubEntry(ForAdmin(Entry(Text("Name", Row("One")))));

        IRenderedComponent<CatalogEntryComponent> component = Open(query: query);

        component.Find($"{box} p").TextContent.ShouldBe(expected);
    }

    [Theory]
    [InlineData("?approved=abc&skipped=1")]
    [InlineData("?approved=-1")]
    [InlineData("?approved=99999999999")]
    [InlineData("?skipped=3")]
    public void Render_WithACountThePageCannotRead_ShowsThePageWithNoNote(string query)
    {
        StubEntry(Entry(Text("Name", Row("One"))));

        IRenderedComponent<CatalogEntryComponent> component = Open(query: query);

        component.Find("h1").TextContent.ShouldBe("The Bird and Baby");
        component.FindAll(".status-message").ShouldBeEmpty();
    }

    [Fact]
    public void Render_WhenTheEntryDoesNotLoad_ShowsTheReasonAndStillTheResultOfTheApprove()
    {
        // Arrange: the approve happened, even when the page cannot load after its redirect.
        StubFailure(new ProblemDetails { Status = 429 });

        // Act
        IRenderedComponent<CatalogEntryComponent> component = Open("deed", "?approved=3&skipped=0");

        // Assert
        component.Find("h1").TextContent.ShouldBe("Wpis katalogu");
        component.Find(".head-actions a").GetAttribute("href").ShouldBe("/catalog?kind=Deed");
        component.Find(".error-message .problem-headline").TextContent.ShouldBe("Zbyt wiele żądań. Odczekaj chwilę i spróbuj ponownie.");
        component.Find(".status-success p").TextContent.ShouldBe("Zatwierdzono 3 tłumaczenia.");
        component.FindAll("table, form").ShouldBeEmpty();
    }

    [Fact]
    public void Render_WhenTheEntryDoesNotLoadForNoKnownReason_SaysWhatDidNotLoad()
    {
        StubFailure(new ProblemDetails());

        IRenderedComponent<CatalogEntryComponent> component = Open();

        component.Find(".error-message .problem-headline").TextContent.ShouldBe("Nie udało się wczytać wpisu katalogu.");
    }

    [Fact]
    public void Render_AnEntryThatDoesNotExist_AsksForTheNotFoundPage()
    {
        // Arrange
        StubFailure(new ProblemDetails { Status = 404 });
        bool notFound = false;
        Services.GetRequiredService<NavigationManager>().OnNotFound += (_, _) => notFound = true;

        // Act
        IRenderedComponent<CatalogEntryComponent> component = Open();

        // Assert
        notFound.ShouldBeTrue();
        component.FindAll(".error-message").ShouldBeEmpty();
    }

    [Fact]
    public void Render_OpenedFromAFilteredList_KeepsTheListInEveryLinkAndInTheForm()
    {
        // Arrange
        const string listState = "category=Shire&search=Frodo&progress=InProgress&sort=name&page=3&pageSize=25";
        TranslationListItemResponse row = Row("One", "Jeden", TranslationStatus.Draft, canApprove: true);
        StubEntry(ForAdmin(Entry(Text("Name", row))));

        // Act
        IRenderedComponent<CatalogEntryComponent> component = Open(query: $"?{listState}&approved=3&skipped=1&lastText=saved");

        // Assert: the notes of the last press stay behind.
        component.Find(".head-actions a").GetAttribute("href").ShouldBe($"/catalog?kind=Quest&{listState}");
        component.Find("tbody a").GetAttribute("href").ShouldBe($"/editor/{row.Id.Value}?entry=Quest%2F1879048439&{listState}");
        component.Find("form[method=post]").GetAttribute("action").ShouldBe($"{EntryAddress}?{listState}");
    }

    [Theory]
    [InlineData("Quest", "saved", "Tłumaczenie zapisano. To był ostatni tekst tego zadania.")]
    [InlineData("Quest", "unchanged", "To był ostatni tekst tego zadania.")]
    [InlineData("Deed", "saved", "Tłumaczenie zapisano. To był ostatni tekst tego czynu.")]
    [InlineData("Item", "unchanged", "To był ostatni tekst tego przedmiotu.")]
    [InlineData("NewerKind", "unchanged", "To był ostatni tekst tego wpisu.")]
    public void Render_AfterTheLastText_SaysSoAndWhetherItWasSaved(string kind, string lastText, string expected)
    {
        StubEntry(Entry(Text("Name", Row("One"))) with { Kind = kind });

        IRenderedComponent<CatalogEntryComponent> component = Open(kind, $"?lastText={lastText}");

        component.Find(".status-success p").TextContent.ShouldBe(expected);
    }

    [Theory]
    [InlineData("?lastText=")]
    [InlineData("?lastText=SAVED")]
    [InlineData("?lastText=true")]
    public void Render_WithALastTextItCannotRead_ShowsThePageWithNoNote(string query)
    {
        StubEntry(Entry(Text("Name", Row("One"))));

        IRenderedComponent<CatalogEntryComponent> component = Open(query: query);

        component.Find("h1").TextContent.ShouldBe("The Bird and Baby");
        component.FindAll(".status-message").ShouldBeEmpty();
    }

    [Fact]
    public void Render_AfterASaveOfTheLastTextOfAnEntryThatIsGone_KeepsThePageAndSaysThatItWasSaved()
    {
        // Arrange: an import dropped the entry between the save and this page.
        StubFailure(new ProblemDetails { Status = 404 });
        bool notFound = false;
        Services.GetRequiredService<NavigationManager>().OnNotFound += (_, _) => notFound = true;

        // Act
        IRenderedComponent<CatalogEntryComponent> component = Open(query: "?lastText=saved");

        // Assert
        notFound.ShouldBeFalse();
        component.Find(".status-success p").TextContent.ShouldBe("Tłumaczenie zapisano. To był ostatni tekst tego zadania.");
        component.FindAll(".error-message").Count.ShouldBe(1);
    }

    [Fact]
    public void Render_AfterAnUnsavedLastTextOfAnEntryThatIsGone_AsksForTheNotFoundPage()
    {
        // Arrange: nothing was saved, so there is nothing to tell.
        StubFailure(new ProblemDetails { Status = 404 });
        bool notFound = false;
        Services.GetRequiredService<NavigationManager>().OnNotFound += (_, _) => notFound = true;

        // Act
        Open(query: "?lastText=unchanged");

        // Assert
        notFound.ShouldBeTrue();
    }

    [Fact]
    public void Render_WhenTheEntryDoesNotLoadAfterTheLastText_StillSaysThatItWasSaved()
    {
        StubFailure(new ProblemDetails { Status = 503 });

        IRenderedComponent<CatalogEntryComponent> component = Open("deed", "?lastText=saved");

        component.Find(".status-success p").TextContent.ShouldBe("Tłumaczenie zapisano. To był ostatni tekst tego czynu.");
        component.FindAll(".error-message").Count.ShouldBe(1);
    }

    public CatalogEntryTests()
    {
        Services.AddAntiforgery();
        Services.AddSingleton(_client);
        Services.AddSingleton(StubDiscoveryCache.AdvertisingGet(Rels.CatalogEntries));
        Services.AddScoped<CatalogLoader>();
    }

    private IRenderedComponent<CatalogEntryComponent> Open(string kind = "Quest", string query = "")
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo($"/catalog/{kind}/{Did}{query}");
        return Render<CatalogEntryComponent>(parameters => parameters
            .Add(page => page.Kind, kind)
            .Add(page => page.Did, Did));
    }

    private void StubEntry(CatalogEntryDetailResponse entry) => StubAnswer(ApiResult.Success(entry));

    private void StubFailure(ProblemDetails problem) => StubAnswer(ApiResult.Failure<CatalogEntryDetailResponse>(problem));

    private void StubAnswer(ApiResult<CatalogEntryDetailResponse> answer) =>
        _client
            .GetApiResultAsync<CatalogEntryDetailResponse>(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(answer);

    private static CatalogEntryDetailResponse Entry(params CatalogTextSlotResponse[] slots) =>
        new(Did, "Quest", "The Bird and Baby", "Shire", 7, new CatalogEntryProgressResponse(1, 0, 0, 0, 1, 0), slots);

    private static CatalogEntryDetailResponse ForAdmin(CatalogEntryDetailResponse entry) =>
        entry with { Links = [new LinkDto("https://tms.example/api/v1/translations/approve", Rels.BulkApprove, "POST")] };

    private static CatalogTextSlotResponse Text(string role, TranslationListItemResponse? row, int? step = null) =>
        new(SortOrder: 0, role, step, FileId, GossipId: 1, row);

    private static TranslationListItemResponse Row(
        string english,
        string? polish = null,
        TranslationStatus status = TranslationStatus.Untranslated,
        string? author = null,
        bool canApprove = false) =>
        new(
            TranslationId.Create(),
            FileId,
            GossipId: 1,
            english,
            polish,
            status,
            author is null ? null : new TranslatorSummaryResponse(TranslatorId.Create(), author),
            ChangedAt)
        {
            Links = [new LinkDto("https://tms.example/api/v1/translations/1/translated-text", Rels.Upsert, "PUT")],
            ProposalToApprove = canApprove ? Proposal(polish!, author ?? "Frodo") : null
        };

    private static TranslationProposalSummaryResponse Proposal(string text, string author) =>
        new(
            TranslationProposalId.Create(),
            text,
            new TranslatorSummaryResponse(TranslatorId.Create(), author),
            TranslationProposalOutcome.Waiting)
        {
            Links = [new LinkDto("https://tms.example/api/v1/translations/1/approve", Rels.Approve, "POST")]
        };

    private static string[] CellsOf(IRenderedComponent<CatalogEntryComponent> component, string english) =>
    [
        .. component.FindAll("tbody tr")
            .Single(row => row.QuerySelectorAll("td.col-text").Any(cell => cell.TextContent.Trim() == english))
            .QuerySelectorAll("td")
            .Select(cell => string.Join(' ', cell.TextContent.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)))
    ];

    private static int ColumnsOf(IElement row) =>
        row.QuerySelectorAll("td, th").Sum(cell => int.Parse(cell.GetAttribute("colspan") ?? "1", CultureInfo.InvariantCulture));
}

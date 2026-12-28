using System.Globalization;
using AngleSharp.Dom;
using Bunit.TestDoubles;
using LotroKoniecDev.Frontend.Components.Pages.Glossary;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients.TranslationSystemHttpClients;
using LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.Discovery;
using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Glossary;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using GlossaryComponent = LotroKoniecDev.Frontend.Components.Pages.Glossary.Glossary;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.Glossary;

/// <summary>
/// What each caller sees on the glossary page: the forms follow the links the API sends, never a role
/// (ADR-0040). bUnit binds no posted text, so the real form posts are in <c>GlossaryFormPostTests</c>.
/// </summary>
public sealed class GlossaryTests : BunitContext
{
    private const string UpdateHref = "/advertised/update-term";
    private const string DeleteHref = "/advertised/delete-term";

    private readonly ITranslationSystemClient _client = Substitute.For<ITranslationSystemClient>();

    [Fact]
    public void Render_ForAPlainTranslator_ShowsTheTermsAndNoWayToChangeThem()
    {
        // Arrange
        StubList(ListOf([], Entry("Auctioneer", "Licytator", "zawód", ["Licytatorka", "Licytatorki"])));

        // Act
        IRenderedComponent<GlossaryComponent> component = Render<GlossaryComponent>();

        // Assert
        IElement[] cells = [.. component.Find("[data-testid=glossary-entry]").QuerySelectorAll("td")];
        cells[0].TextContent.ShouldBe("Auctioneer");
        cells[1].QuerySelector("strong").ShouldNotBeNull().TextContent.ShouldBe("Licytator");
        cells[1].TextContent.ShouldContain("Też: Licytatorka, Licytatorki");
        cells[1].TextContent.ShouldNotContain("Bez ostrzeżenia");
        cells[2].TextContent.ShouldBe("zawód");
        cells[3].QuerySelectorAll("a").ShouldHaveSingleItem().TextContent.ShouldBe("Historia");
        component.FindAll("form[method=post]").ShouldBeEmpty();
        component.FindAll("input[type=file]").ShouldBeEmpty();
    }

    [Fact]
    public void Render_ATermWithItsWarningOff_SaysSo()
    {
        // Arrange
        StubList(ListOf([], Entry("Friend", "Znajomy", warnsWhenMissing: false)));

        // Act
        IRenderedComponent<GlossaryComponent> component = Render<GlossaryComponent>();

        // Assert
        component.Find("[data-testid=glossary-entry] .badge").TextContent.ShouldBe("Bez ostrzeżenia");
    }

    [Fact]
    public void Render_ForAReviewer_ShowsTheAddFormWithTheWarningOnAndTheRowActions()
    {
        // Arrange
        GlossaryEntryResponse entry = ChangeableEntry("Shirriff", "Szeryf");
        StubList(ListOf([Rels.Create], entry));

        // Act
        IRenderedComponent<GlossaryComponent> component = Render<GlossaryComponent>();

        // Assert
        IElement form = component.FindAll("form.glossary-form").ShouldHaveSingleItem();
        form.QuerySelectorAll("[name]").Select(field => field.GetAttribute("name")).ShouldBe(
        [
            "TermInput.EnglishTerm", "TermInput.PolishTerm", "TermInput.Note", "TermInput.OtherPolishForms",
            "TermInput.WarnsWhenMissing"
        ]);
        form.QuerySelector("input[type=checkbox]").ShouldNotBeNull().HasAttribute("checked").ShouldBeTrue();
        form.Closest("details").ShouldNotBeNull().HasAttribute("open").ShouldBeFalse();
        string id = entry.Id.Value.ToString();
        component.Find("[data-testid=glossary-entry]").QuerySelectorAll("a")
            .Select(link => (link.TextContent, link.GetAttribute("href")))
            .ShouldBe(
            [
                ("Historia", $"/glossary/history?entry={id}"),
                ("Zmień", $"/glossary?edit={id}#term-{id}"),
                ("Usuń", $"/glossary?confirm-delete={id}#term-{id}")
            ]);
        component.FindAll("input[type=file]").ShouldBeEmpty();
    }

    [Fact]
    public void Render_ForTheAdmin_ShowsTheUploadToo()
    {
        // Arrange
        StubList(ListOf([Rels.Create, Rels.Import], ChangeableEntry("Shirriff", "Szeryf")));

        // Act
        IRenderedComponent<GlossaryComponent> component = Render<GlossaryComponent>();

        // Assert
        IElement file = component.Find("input[type=file]");
        file.GetAttribute("name").ShouldBe("ImportInput.File");
        file.Closest("form").ShouldNotBeNull().GetAttribute("enctype").ShouldBe("multipart/form-data");
    }

    [Fact]
    public void Render_WhenTheQueryOpensATerm_ShowsItsFormWithTheTextAndTheVersion()
    {
        // Arrange
        GlossaryEntryResponse entry = ChangeableEntry("Auctioneer", "Licytator", "zawód", ["Licytatorka", "Licytatorki"], false);
        StubList(ListOf([], entry, ChangeableEntry("Shirriff", "Szeryf")));
        Navigation().NavigateTo($"/glossary?search=a&page=2&edit={entry.Id.Value}");

        // Act
        IRenderedComponent<GlossaryComponent> component = Render<GlossaryComponent>();

        // Assert
        IElement form = component.FindAll("tr.glossary-edit form").ShouldHaveSingleItem();
        form.QuerySelector("[name='TermInput.EnglishTerm']").ShouldNotBeNull().GetAttribute("value").ShouldBe("Auctioneer");
        form.QuerySelector("[name='TermInput.PolishTerm']").ShouldNotBeNull().GetAttribute("value").ShouldBe("Licytator");
        form.QuerySelector("[name='TermInput.Note']").ShouldNotBeNull().GetAttribute("value").ShouldBe("zawód");
        form.QuerySelector("[name='TermInput.OtherPolishForms']").ShouldNotBeNull().TextContent.ShouldBe("Licytatorka\nLicytatorki");
        form.QuerySelector("[name='TermInput.WarnsWhenMissing']").ShouldNotBeNull().HasAttribute("checked").ShouldBeFalse();
        form.QuerySelector("[name='TermInput.Version']").ShouldNotBeNull().GetAttribute("value")
            .ShouldBe(entry.Version.ToString(CultureInfo.InvariantCulture));
        form.GetAttribute("autocomplete").ShouldBe("off");
        form.QuerySelector("a").ShouldNotBeNull().GetAttribute("href").ShouldBe("/glossary?search=a&page=2");
        component.Find($"#term-{entry.Id.Value} span.is-disabled").TextContent.ShouldBe("Zmień");
    }

    [Fact]
    public void Render_WhenTheQueryAsksToRemoveATerm_AsksAQuestionThatNamesIt()
    {
        // Arrange
        GlossaryEntryResponse entry = ChangeableEntry("Shirriff", "Szeryf");
        StubList(ListOf([], entry));
        Navigation().NavigateTo($"/glossary?confirm-delete={entry.Id.Value}");

        // Act
        IRenderedComponent<GlossaryComponent> component = Render<GlossaryComponent>();

        // Assert
        IElement question = component.Find(".version-delete-confirm");
        question.TextContent.ShouldContain("Na pewno usunąć termin „Shirriff” → „Szeryf”?");
        question.QuerySelector("button").ShouldNotBeNull().TextContent.ShouldBe("Tak, usuń");
        question.QuerySelector("a").ShouldNotBeNull().GetAttribute("href").ShouldBe("/glossary");
        component.Find($"#term-{entry.Id.Value} span.is-disabled").TextContent.ShouldBe("Usuń");
    }

    [Theory]
    [InlineData("edit")]
    [InlineData("confirm-delete")]
    public void Render_WhenTheQueryNamesATermWithNoLinks_OpensNothing(string parameter)
    {
        // Arrange: the address alone never opens a change for a plain translator.
        GlossaryEntryResponse entry = Entry("Shirriff", "Szeryf");
        StubList(ListOf([], entry));
        Navigation().NavigateTo($"/glossary?{parameter}={entry.Id.Value}");

        // Act
        IRenderedComponent<GlossaryComponent> component = Render<GlossaryComponent>();

        // Assert
        component.FindAll("form[method=post]").ShouldBeEmpty();
        component.FindAll("[data-testid=glossary-entry]").Count.ShouldBe(1);
    }

    [Theory]
    [InlineData("edit=zzz")]
    [InlineData("confirm-delete=")]
    [InlineData("page=abc")]
    [InlineData("page=-3")]
    [InlineData("done=zzz")]
    [InlineData("added=zzz&alreadyPresent=1")]
    [InlineData("added=3")]
    public void Render_WithAValueThatCannotBeRead_ShowsThePlainList(string query)
    {
        // Arrange
        StubList(ListOf([], ChangeableEntry("Shirriff", "Szeryf")));
        Navigation().NavigateTo($"/glossary?{query}");

        // Act
        IRenderedComponent<GlossaryComponent> component = Render<GlossaryComponent>();

        // Assert
        component.FindAll("[data-testid=glossary-entry]").Count.ShouldBe(1);
        component.FindAll("form[method=post], .status-message").ShouldBeEmpty();
    }

    [Theory]
    [InlineData("done=added", "Dodano termin.")]
    [InlineData("done=changed", "Zapisano zmianę terminu.")]
    [InlineData("done=removed", "Usunięto termin.")]
    [InlineData("added=342&alreadyPresent=0", "Wczytano plik. Dodane terminy: 342. Terminy, które glosariusz już miał: 0.")]
    public void Render_AfterARedirect_ConfirmsWhatHappened(string query, string expected)
    {
        // Arrange
        StubList(ListOf([], Entry("Shirriff", "Szeryf")));
        Navigation().NavigateTo($"/glossary?{query}");

        // Act
        IRenderedComponent<GlossaryComponent> component = Render<GlossaryComponent>();

        // Assert
        component.Find(".status-message.status-success").TextContent.Trim().ShouldBe(expected);
    }

    [Fact]
    public async Task Render_WithASearchAndAPage_AsksTheApiForThem()
    {
        // Arrange
        StubList(ListOf([], Entry("Shirriff", "Szeryf")));
        Navigation().NavigateTo("/glossary?search=Shirriff&page=2");

        // Act
        IRenderedComponent<GlossaryComponent> component = Render<GlossaryComponent>();

        // Assert: only the call shows what the API was asked for.
        component.Find("#search").GetAttribute("value").ShouldBe("Shirriff");
        await _client.Received(1).GetApiResultAsync<PaginationResponse<GlossaryEntryResponse>>(
            $"{StubDiscoveryCache.HrefFor(Rels.Glossary)}?search=Shirriff&page=2&pageSize=100", Arg.Any<CancellationToken>());
    }

    [Fact]
    public void Render_Pager_FollowsTheServersLinksAndKeepsTheSearch()
    {
        // Arrange
        StubList(ListOf([Rels.PreviousPage, Rels.NextPage], Entry("Shirriff", "Szeryf")) with { Page = 2, TotalCount = 300 });
        Navigation().NavigateTo("/glossary?search=a&page=2&done=changed");

        // Act
        IRenderedComponent<GlossaryComponent> component = Render<GlossaryComponent>();

        // Assert
        component.FindAll("nav.pager a").Select(link => link.GetAttribute("href"))
            .ShouldBe(["/glossary?search=a", "/glossary?search=a&page=3"]);
        component.Find(".pager-status").TextContent.ShouldBe("Strona 2 z 3");
    }

    [Theory]
    [InlineData("", "Na tej stronie glosariusza nie ma żadnego terminu.")]
    [InlineData("?search=Balrog", "Żaden termin nie pasuje do wyszukiwania.")]
    public void Render_WithNoTerms_SaysWhyThePageIsEmpty(string query, string expected)
    {
        // Arrange
        StubList(ListOf([Rels.Create]));
        Navigation().NavigateTo($"/glossary{query}");

        // Act
        IRenderedComponent<GlossaryComponent> component = Render<GlossaryComponent>();

        // Assert
        component.Find(".empty p").TextContent.Trim().ShouldBe(expected);
        component.FindAll("form.glossary-form").Count.ShouldBe(1);
    }

    [Fact]
    public void Render_WhenTheGlossaryCannotBeLoaded_ShowsTheErrorAndNoForms()
    {
        // Arrange
        _client.GetApiResultAsync<PaginationResponse<GlossaryEntryResponse>>(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Failure<PaginationResponse<GlossaryEntryResponse>>(new() { Status = 503 }));

        // Act
        IRenderedComponent<GlossaryComponent> component = Render<GlossaryComponent>();

        // Assert
        component.Find(".error-message").TextContent.ShouldContain("Usługa jest chwilowo niedostępna.");
        component.FindAll("form[method=post], table").ShouldBeEmpty();
    }

    [Fact]
    public void Render_Always_PointsToTheWikiForTheTermsStillBeingAgreed()
    {
        // Arrange
        StubList(ListOf([]));

        // Act
        IRenderedComponent<GlossaryComponent> component = Render<GlossaryComponent>();

        // Assert
        component.Find(".page-head .lede a").GetAttribute("href")
            .ShouldBe("https://github.com/koniecdev/LotroKoniecDev/wiki/S%C5%82ownik");
        component.Find(".page-head .head-actions a").GetAttribute("href").ShouldBe("/glossary/history");
    }

    [Theory]
    [InlineData("", 0)]
    [InlineData("?search=a", 1)]
    public void Render_TheClearLink_ShowsOnlyForASearch(string query, int links)
    {
        // Arrange
        StubList(ListOf([], Entry("Shirriff", "Szeryf")));
        Navigation().NavigateTo($"/glossary{query}");

        // Act
        IRenderedComponent<GlossaryComponent> component = Render<GlossaryComponent>();

        // Assert
        component.FindAll(".filter-actions a").Select(link => (link.TextContent, link.GetAttribute("href")))
            .ShouldBe(Enumerable.Repeat(("Wyczyść", (string?)"/glossary"), links));
    }

    [Fact]
    public void Render_ATermWithNoOtherForms_ShowsOnlyItsPolish()
    {
        // Arrange
        StubList(ListOf([], Entry("Shirriff", "Szeryf")));

        // Act
        IRenderedComponent<GlossaryComponent> component = Render<GlossaryComponent>();

        // Assert
        component.Find("[data-testid=glossary-entry]").QuerySelectorAll("td")[1].TextContent.Trim().ShouldBe("Szeryf");
    }

    [Fact]
    public void Render_WhenTheQueryAsksToRemoveOneOfTwoTerms_AsksOnlyAboutThatOne()
    {
        // Arrange
        GlossaryEntryResponse bounder = ChangeableEntry("Bounder", "Pogranicznik");
        StubList(ListOf([], ChangeableEntry("Shirriff", "Szeryf"), bounder));
        Navigation().NavigateTo($"/glossary?confirm-delete={bounder.Id.Value}");

        // Act
        IRenderedComponent<GlossaryComponent> component = Render<GlossaryComponent>();

        // Assert: the marked row draws no line between the term and its question.
        component.FindAll(".version-delete-confirm").ShouldHaveSingleItem().TextContent.ShouldContain("„Bounder” → „Pogranicznik”");
        component.FindAll("tr.has-delete-question").ShouldHaveSingleItem().Id.ShouldBe($"term-{bounder.Id.Value}");
    }

    [Fact]
    public void Render_WhenTheServerOffersNoOtherPage_DrawsNoPager()
    {
        // Arrange
        StubList(ListOf([], Entry("Shirriff", "Szeryf")));

        // Act
        IRenderedComponent<GlossaryComponent> component = Render<GlossaryComponent>();

        // Assert
        component.FindAll("nav.pager").ShouldBeEmpty();
    }

    [Theory]
    [InlineData(Rels.NextPage, 1, "Następna →", "/glossary?page=2", "← Poprzednia")]
    [InlineData(Rels.PreviousPage, 2, "← Poprzednia", "/glossary", "Następna →")]
    public void Render_PagerAtAnEndOfTheList_KeepsTheMissingSideInert(
        string offeredRel, int page, string linkText, string href, string inertText)
    {
        // Arrange
        StubList(ListOf([offeredRel], Entry("Shirriff", "Szeryf")) with { Page = page, TotalCount = 200 });
        Navigation().NavigateTo($"/glossary?page={page}");

        // Act
        IRenderedComponent<GlossaryComponent> component = Render<GlossaryComponent>();

        // Assert
        IElement link = component.FindAll("nav.pager a").ShouldHaveSingleItem();
        (link.TextContent, link.GetAttribute("href")).ShouldBe((linkText, href));
        component.Find("nav.pager span.is-disabled").TextContent.ShouldBe(inertText);
    }

    [Fact]
    public void Render_TheDeleteQuestion_CancelsBackToTheSamePageOfTheSearch()
    {
        // Arrange
        GlossaryEntryResponse entry = ChangeableEntry("Shirriff", "Szeryf");
        StubList(ListOf([], entry));
        Navigation().NavigateTo($"/glossary?search=a&page=2&confirm-delete={entry.Id.Value}");

        // Act
        IRenderedComponent<GlossaryComponent> component = Render<GlossaryComponent>();

        // Assert
        component.Find(".version-delete-confirm a").GetAttribute("href").ShouldBe("/glossary?search=a&page=2");
    }

    [Theory]
    [InlineData("TermInput.EnglishTerm", "100")]
    [InlineData("TermInput.PolishTerm", "100")]
    [InlineData("TermInput.Note", "500")]
    public void Render_ATermField_TakesAsManyCharactersAsTheApi(string field, string expected)
    {
        // Arrange: the limits of spec 0024, which the website cannot reference.
        StubList(ListOf([Rels.Create]));

        // Act
        IRenderedComponent<GlossaryComponent> component = Render<GlossaryComponent>();

        // Assert
        component.Find($"[name='{field}']").GetAttribute("maxlength").ShouldBe(expected);
    }

    [Fact]
    public void Render_WithTheAddFormAndTheChangeForm_EveryLabelNamesAFieldOfItsOwnForm()
    {
        // Arrange
        GlossaryEntryResponse entry = ChangeableEntry("Shirriff", "Szeryf");
        StubList(ListOf([Rels.Create], entry));
        Navigation().NavigateTo($"/glossary?edit={entry.Id.Value}");
        string[] fields = ["TermInput.EnglishTerm", "TermInput.PolishTerm", "TermInput.Note", "TermInput.OtherPolishForms"];

        // Act
        IRenderedComponent<GlossaryComponent> component = Render<GlossaryComponent>();

        // Assert
        component.FindAll("form.glossary-form")
            .SelectMany(form => form.QuerySelectorAll("label[for]")
                .Select(label => form.QuerySelector($"#{label.GetAttribute("for")}")?.GetAttribute("name")))
            .ShouldBe([.. fields, .. fields]);
        component.FindAll("form.glossary-form [id]").Select(field => field.Id).ShouldBeUnique();
    }

    [Fact]
    public void Render_WithTheAddFormAndTheChangeForm_EachEnglishFieldIsDescribedByTheHintOfItsOwnForm()
    {
        // Arrange
        GlossaryEntryResponse entry = ChangeableEntry("Shirriff", "Szeryf");
        StubList(ListOf([Rels.Create], entry));
        Navigation().NavigateTo($"/glossary?edit={entry.Id.Value}");
        const string hint = "Trzy kropki na początku lub na końcu znaczą „dowolne słowa”, na przykład „… Trainer”.";

        // Act
        IRenderedComponent<GlossaryComponent> component = Render<GlossaryComponent>();

        // Assert
        component.FindAll("form.glossary-form")
            .Select(form => form.QuerySelector(
                $"#{form.QuerySelector("[name='TermInput.EnglishTerm']")?.GetAttribute("aria-describedby")}")?.TextContent.Trim())
            .ShouldBe([hint, hint]);
    }

    public GlossaryTests()
    {
        Services.AddAntiforgery();
        Services.AddSingleton(_client);
        Services.AddSingleton(StubDiscoveryCache.AdvertisingGet(Rels.Glossary));
        Services.AddScoped<GlossaryLoader>();
        AddAuthorization().SetAuthorized("Frodo");
    }

    private BunitNavigationManager Navigation() =>
        (BunitNavigationManager)Services.GetRequiredService<NavigationManager>();

    private void StubList(PaginationResponse<GlossaryEntryResponse> list) =>
        _client.GetApiResultAsync<PaginationResponse<GlossaryEntryResponse>>(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Success(list));

    private static PaginationResponse<GlossaryEntryResponse> ListOf(string[] rels, params GlossaryEntryResponse[] entries) =>
        new()
        {
            Items = entries,
            Page = 1,
            PageSize = 100,
            TotalCount = entries.Length,
            Links = [.. rels.Select(rel => new LinkDto($"/advertised/{rel}", rel, "GET"))]
        };

    private static GlossaryEntryResponse Entry(
        string englishTerm, string polishTerm, string? note = null, string[]? otherPolishForms = null, bool warnsWhenMissing = true) =>
        new(GlossaryEntryId.Create(), englishTerm, polishTerm, note, otherPolishForms ?? [], warnsWhenMissing, Version: 7);

    private static GlossaryEntryResponse ChangeableEntry(
        string englishTerm, string polishTerm, string? note = null, string[]? otherPolishForms = null, bool warnsWhenMissing = true)
    {
        GlossaryEntryResponse entry = Entry(englishTerm, polishTerm, note, otherPolishForms, warnsWhenMissing);
        entry.Links = [new LinkDto(UpdateHref, Rels.Update, "PUT"), new LinkDto(DeleteHref, Rels.Delete, "DELETE")];
        return entry;
    }
}

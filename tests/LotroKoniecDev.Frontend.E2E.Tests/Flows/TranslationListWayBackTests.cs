using System.Collections.Specialized;
using System.Globalization;
using System.Web;
using LotroKoniecDev.Frontend.E2E.Tests.Infrastructure;
using Microsoft.Playwright;
using Shouldly;

namespace LotroKoniecDev.Frontend.E2E.Tests.Flows;

/// <summary>
/// #1452: a translator works through one search row by row, so the editor's way back must show the same
/// list. #1756: a FileId opens the texts of its file in a new tab, and the list it was clicked on stays as it
/// was. The rows come from the shared seed (<see cref="TranslationRowsSeed"/>), and their English carries a
/// token no other flow uses.
/// </summary>
public sealed class TranslationListWayBackTests : E2ETestBase
{
    private const string Untranslated = "Untranslated";
    private const string PageSize = "25";
    private static readonly LocatorWaitForOptions LongWait = new() { Timeout = 30_000 };

    [Fact]
    public async Task Search_status_and_page_survive_edit_save_and_the_way_back()
    {
        // Arrange: the admin seeds the rows, then filters the list and opens its second page.
        string token = Fixture.TranslationRows.WayBackToken;
        await AuthActions.LoginAsync(Page, Fixture, Fixture.Admin);
        await Fixture.TranslationRows.EnsureSeededAsync(Page, Fixture.FrontendBaseUrl);

        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}/translations");
        await Page.GetByLabel("Wyszukaj", new() { Exact = true }).FillAsync(token);
        await Page.GetByLabel("Status", new() { Exact = true }).SelectOptionAsync(Untranslated);
        await Page.GetByLabel("Na stronie", new() { Exact = true }).SelectOptionAsync(PageSize);
        await Page.GetByRole(AriaRole.Button, new() { Name = "Filtruj", Exact = true }).ClickAsync();
        await Page.GetByText("Strona 1 z 2", new() { Exact = true }).WaitForAsync(LongWait);
        await Page.Locator("nav.pager a[rel=next]").ClickAsync();
        await Page.GetByText("Strona 2 z 2", new() { Exact = true }).WaitForAsync(LongWait);

        // Act: edit a row of that page, save, and go back.
        await Page.GetByRole(AriaRole.Link, new() { Name = "Edytuj", Exact = true }).First.ClickAsync();
        ILocator translation = Page.GetByLabel("Tłumaczenie polskie", new() { Exact = true });
        await translation.WaitForAsync(LongWait);
        await translation.FillAsync("Wróciłem do tej samej listy");
        await Page.GetByRole(AriaRole.Button, new() { Name = "Zapisz", Exact = true }).ClickAsync();
        await Page.GetByText("Tłumaczenie zapisano.", new() { Exact = true }).WaitForAsync(LongWait);
        NameValueCollection savedQuery = QueryOf(Page.Url);
        await Page.GetByRole(AriaRole.Link, new() { Name = "Wróć do listy" }).ClickAsync();
        await Page.WaitForURLAsync(url => new Uri(url).AbsolutePath == "/translations");
        await Page.GetByText("Strona 2 z 2", new() { Exact = true }).WaitForAsync(LongWait);

        // Assert: the redirect after the save kept the state, and the list shows the same filters and page.
        savedQuery["search"].ShouldBe(token);
        savedQuery["saved"].ShouldBe("true");

        NameValueCollection listQuery = QueryOf(Page.Url);
        listQuery["search"].ShouldBe(token);
        listQuery["status"].ShouldBe(Untranslated);
        listQuery["page"].ShouldBe("2");
        listQuery["pageSize"].ShouldBe(PageSize);
        listQuery["saved"].ShouldBeNull();
        (await Page.GetByLabel("Wyszukaj", new() { Exact = true }).InputValueAsync()).ShouldBe(token);
        (await Page.GetByLabel("Status", new() { Exact = true }).InputValueAsync()).ShouldBe(Untranslated);
        (await Page.GetByLabel("Na stronie", new() { Exact = true }).InputValueAsync()).ShouldBe(PageSize);
    }

    [Fact]
    public async Task FileId_opens_the_whole_file_in_a_new_tab_and_leaves_the_list_as_it_was()
    {
        // Arrange: a filtered list with a tick no form has sent yet, so a reload of the page would lose it.
        string fileId = TranslationRowsSeed.WayBackFileId.ToString(CultureInfo.InvariantCulture);
        await AuthActions.LoginAsync(Page, Fixture, Fixture.Admin);
        await Fixture.TranslationRows.EnsureSeededAsync(Page, Fixture.FrontendBaseUrl);

        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}/translations");
        await Page.GetByLabel("Wyszukaj", new() { Exact = true }).FillAsync(Fixture.TranslationRows.WayBackToken);
        await Page.GetByLabel("Status", new() { Exact = true }).SelectOptionAsync(Untranslated);
        await Page.GetByLabel("Na stronie", new() { Exact = true }).SelectOptionAsync(PageSize);
        await Page.GetByRole(AriaRole.Button, new() { Name = "Filtruj", Exact = true }).ClickAsync();
        await Page.GetByText("Strona 1 z 2", new() { Exact = true }).WaitForAsync(LongWait);
        ILocator unsentTick = Page.GetByLabel("Tylko rozbieżne tłumaczenia", new() { Exact = true });
        await unsentTick.CheckViaLabelAsync();
        string listUrl = Page.Url;
        ILocator fileIdLink = Page.GetByRole(
            AriaRole.Link, new() { Name = $"Pokaż wszystkie teksty pliku {fileId} w nowej karcie", Exact = true }).First;
        // Read before the click, because the pointer then rests on the link and gives it the hover colour.
        string fileIdColor = await fileIdLink.EvaluateAsync<string>("link => getComputedStyle(link).color");

        // Act
        IPage newTab = await Page.RunAndWaitForPopupAsync(() => fileIdLink.ClickAsync());
        await newTab.GetByText($"Znaleziono: {TranslationRowsSeed.RowsPerFlow}", new() { Exact = true }).WaitForAsync(LongWait);

        // Assert
        new Uri(newTab.Url).PathAndQuery.ShouldBe($"/translations?search={fileId}");
        (await newTab.GetByLabel("Wyszukaj", new() { Exact = true }).InputValueAsync()).ShouldBe(fileId);
        Page.Url.ShouldBe(listUrl);
        (await unsentTick.IsCheckedAsync()).ShouldBeTrue();
        (await fileIdLink.EvaluateAsync<string>("link => getComputedStyle(link).textDecorationLine")).ShouldBe("underline");
        fileIdColor.ShouldBe(await Page.Locator(".guide-links a").First.EvaluateAsync<string>("link => getComputedStyle(link).color"));
    }

    public TranslationListWayBackTests(PlaywrightStackFixture fixture) : base(fixture)
    {
    }

    private static NameValueCollection QueryOf(string url) =>
        HttpUtility.ParseQueryString(new Uri(url).Query);
}

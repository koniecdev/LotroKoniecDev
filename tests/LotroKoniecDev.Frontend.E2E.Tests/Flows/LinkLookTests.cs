using System.Globalization;
using LotroKoniecDev.Frontend.E2E.Tests.Infrastructure;
using Microsoft.Playwright;
using Shouldly;

namespace LotroKoniecDev.Frontend.E2E.Tests.Flows;

/// <summary>
/// A link inside page text has the accent colour and an underline, and a menu link, a card or a button has no
/// underline (#1935). Only a browser computes the styles.
/// </summary>
public sealed class LinkLookTests : E2ETestBase
{
    private const string Underline = "underline";

    /// <summary>The line and the colour of each link, and the accent colour as the browser writes it.</summary>
    private const string LooksOfLinks =
        """
        links => {
            const probe = document.body.appendChild(document.createElement('span'));
            probe.style.color = 'var(--accent-hi)';
            const accent = getComputedStyle(probe).color;
            probe.remove();
            return links.map(link => {
                const style = getComputedStyle(link);
                return `${style.textDecorationLine} ${style.color === accent ? 'accent' : style.color}`;
            });
        }
        """;

    private const string LinesOfLinks = "links => links.map(link => getComputedStyle(link).textDecorationLine)";

    private const string ColorAfterTheTransition =
        """
        async element => {
            await Promise.all(element.getAnimations().map(animation => animation.finished));
            return getComputedStyle(element).color;
        }
        """;

    private static readonly LocatorWaitForOptions LongWait = new() { Timeout = 30_000 };

    [Theory]
    [InlineData("/regulamin", ".legal-sec a")]
    [InlineData("/instalacja", ".notice-list a")]
    [InlineData("/account", "main dl a")]
    [InlineData("/", ".risk-note a")]
    [InlineData("/", ".foot-data-credit a")]
    public async Task Links_inside_the_text_of_a_page_look_like_links(string path, string selector)
    {
        // Arrange
        await AuthActions.LoginAsync(Page, Fixture, Fixture.Admin);
        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}{path}");
        ILocator links = Page.Locator(selector);
        await links.First.WaitForAsync(LongWait);

        // The mouse still stands where it signed in, and a link under it has another colour.
        await Page.Mouse.MoveAsync(0, 0);

        // Act
        string[] looks = await links.EvaluateAllAsync<string[]>(LooksOfLinks);

        // Assert
        looks.ShouldNotBeEmpty();
        looks.ShouldAllBe(look => look == $"{Underline} accent");
    }

    [Fact]
    public async Task The_editors_links_to_the_rows_with_the_same_English_look_like_links()
    {
        // Arrange: two rows of the group get two Polish texts, so the third one shows both links.
        await AuthActions.LoginAsync(Page, Fixture, Fixture.Admin);
        await Fixture.TranslationRows.EnsureSeededAsync(Page, Fixture.FrontendBaseUrl);
        string[] editors = await ReadTheFirstEditorAddressesAsync(3);
        await SaveAsync(editors[0], "Pierwszy tekst");
        await SaveAsync(editors[1], "Drugi tekst");
        await Page.GotoAsync(editors[2]);
        await Page.Locator("a.same-source-conflict-link").WaitForAsync(LongWait);
        await Page.Mouse.MoveAsync(0, 0);

        // Act
        string[] looks = await Page.Locator(".same-source-capped a").EvaluateAllAsync<string[]>(LooksOfLinks);

        // Assert
        looks.ShouldBe(Enumerable.Repeat($"{Underline} accent", 2));
    }

    [Theory]
    [InlineData("/", ".brand")]
    [InlineData("/", ".nav-discord")]
    [InlineData("/", "a.nav-link")]
    [InlineData("/", ".foot-links a")]
    [InlineData("/", "a.btn")]
    [InlineData("/dashboard", ".catalog-sum")]
    [InlineData("/account", ".action-row")]
    [InlineData("/regulamin", ".legal-toc a")]
    public async Task Menu_links_cards_and_buttons_have_no_underline(string path, string selector)
    {
        // Arrange: the sums of the catalog need its rows.
        await AuthActions.LoginAsync(Page, Fixture, Fixture.Admin);
        await Fixture.TranslationRows.EnsureSeededAsync(Page, Fixture.FrontendBaseUrl);
        await Fixture.Catalog.EnsureSeededAsync(Page, Fixture.FrontendBaseUrl);
        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}{path}");
        ILocator links = Page.Locator(selector);
        await links.First.WaitForAsync(LongWait);

        // Act
        string[] lines = await links.EvaluateAllAsync<string[]>(LinesOfLinks);

        // Assert
        lines.ShouldNotBeEmpty();
        lines.ShouldAllBe(line => line == "none");
    }

    [Theory]
    [InlineData("/regulamin", ".legal-sec a", ".legal-sec a")]
    [InlineData("/dashboard", ".catalog-sum", ".catalog-sum-label")]
    [InlineData("/", ".risk-note a", ".risk-note a")]
    [InlineData("/", ".foot-data-credit a", ".foot-data-credit a")]
    public async Task A_link_changes_its_colour_under_the_mouse(string path, string link, string coloured)
    {
        // Arrange: on „Panel” the whole row is the link, and only its name has the colour.
        await AuthActions.LoginAsync(Page, Fixture, Fixture.Admin);
        await Fixture.TranslationRows.EnsureSeededAsync(Page, Fixture.FrontendBaseUrl);
        await Fixture.Catalog.EnsureSeededAsync(Page, Fixture.FrontendBaseUrl);
        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}{path}");
        await Page.Locator(link).First.WaitForAsync(LongWait);
        await Page.Mouse.MoveAsync(0, 0);
        ILocator name = Page.Locator(coloured).First;
        string before = await name.EvaluateAsync<string>(ColorAfterTheTransition);

        // Act
        await Page.Locator(link).First.HoverAsync();
        string hovered = await name.EvaluateAsync<string>(ColorAfterTheTransition);

        // Assert
        hovered.ShouldNotBe(before);
    }

    [Fact]
    public async Task A_gold_button_keeps_the_colour_of_its_label_under_the_mouse()
    {
        // Arrange
        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}/");
        ILocator button = Page.Locator(".hero-actions a.btn-primary");
        await button.WaitForAsync(LongWait);
        string before = await button.EvaluateAsync<string>(ColorAfterTheTransition);

        // Act
        await button.HoverAsync();
        string hovered = await button.EvaluateAsync<string>(ColorAfterTheTransition);

        // Assert
        hovered.ShouldBe(before);
    }

    public LinkLookTests(PlaywrightStackFixture fixture) : base(fixture)
    {
    }

    private async Task<string[]> ReadTheFirstEditorAddressesAsync(int count)
    {
        await Page.GotoAsync(string.Create(
            CultureInfo.InvariantCulture,
            $"{Fixture.FrontendBaseUrl}/translations?search={Fixture.TranslationRows.ManyRowsToken}"));
        ILocator links = Page.GetByRole(AriaRole.Link, new() { Name = "Edytuj", Exact = true });
        await links.First.WaitForAsync(LongWait);
        string[] addresses = await links.EvaluateAllAsync<string[]>("links => links.map(link => link.href)");

        return addresses[..count];
    }

    private async Task SaveAsync(string editor, string polish)
    {
        await Page.GotoAsync(editor);
        await Page.GetByLabel("Tłumaczenie polskie", new() { Exact = true }).FillAsync(polish);
        await Page.GetByRole(AriaRole.Button, new() { Name = "Zapisz", Exact = true }).ClickAsync();
        await Page.GetByText("Tłumaczenie zapisano.", new() { Exact = true }).WaitForAsync(LongWait);
    }
}

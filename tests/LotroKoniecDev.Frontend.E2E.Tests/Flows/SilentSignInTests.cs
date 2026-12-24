using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using LotroKoniecDev.Frontend.E2E.Tests.Infrastructure;
using Microsoft.Playwright;
using Shouldly;

namespace LotroKoniecDev.Frontend.E2E.Tests.Flows;

/// <summary>
/// #1099 (ADR-0087): a user who ticked "Zapamiętaj mnie" comes back to a public page and is signed in with
/// no click. The website and the sign-in server are two different sites to the browser here, so the flow
/// with the clicked link also proves that the sign-in server's cookie is not SameSite=Strict.
/// </summary>
public sealed partial class SilentSignInTests : E2ETestBase
{
    private const string PublicPath = "/regulamin";
    private const string PublicPageTitle = "Regulamin";
    private const string AuthorizePath = "/connect/authorize";

    /// <summary>The place an inline save ends on. No row needs to be there.</summary>
    private const string ListAfterASave = "/translations?pageSize=25#saved-0b8f7c1e-5d2a-4c3b-9e8f-1a2b3c4d5e6f";

    private static readonly LocatorWaitForOptions LongWait = new() { Timeout = 30_000 };

    private readonly ConcurrentQueue<IRequest> _requests = new();

    [Fact]
    public async Task A_remembered_user_who_reopens_the_browser_is_signed_in_on_a_public_page()
    {
        // Arrange
        await SignInAsync(rememberMe: true);
        await ReopenTheBrowserAsync();
        WatchRequests();

        // Act
        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}{PublicPath}?from=discord");

        // Assert
        Page.Url.ShouldBe($"{Fixture.FrontendBaseUrl}{PublicPath}?from=discord");
        (await LogoutButton().IsVisibleAsync()).ShouldBeTrue();
        RequestsToAuthorize().ShouldBe(1);
        CspViolations.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_user_who_did_not_tick_the_box_and_reopens_the_browser_must_sign_in()
    {
        // Arrange
        await SignInAsync(rememberMe: false);
        await ReopenTheBrowserAsync();
        WatchRequests();

        // Act
        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}{PublicPath}");
        bool isLoginLinkShown = await LoginLink().IsVisibleAsync();
        int requestsFromThePublicPage = RequestsToTheSignInServer();
        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}/account");

        // Assert
        isLoginLinkShown.ShouldBeTrue();
        requestsFromThePublicPage.ShouldBe(0);
        (await Page.GetByLabel(FieldLabels.Email).IsVisibleAsync()).ShouldBeTrue();
    }

    [Fact]
    public async Task A_visitor_who_never_signed_in_is_not_sent_to_the_sign_in_server()
    {
        // Arrange
        WatchRequests();

        // Act
        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}{PublicPath}");

        // Assert
        (await LoginLink().IsVisibleAsync()).ShouldBeTrue();
        RequestsToTheSignInServer().ShouldBe(0);
    }

    [Fact]
    public async Task A_remembered_user_who_signs_out_stays_signed_out()
    {
        // Arrange
        await SignInAsync(rememberMe: true);
        await AuthActions.LogoutAsync(Page);
        WatchRequests();

        // Act
        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}{PublicPath}");

        // Assert
        (await LoginLink().IsVisibleAsync()).ShouldBeTrue();
        RequestsToTheSignInServer().ShouldBe(0);
    }

    /// <summary>Blazor's script loads the next page with a fetch, which cannot make the trip itself.</summary>
    [Fact]
    public async Task A_link_clicked_in_a_tab_left_open_opens_the_page_signed_in()
    {
        // Arrange
        await SignInAsync(rememberMe: true);
        await EndTheWebsiteSessionAsync();
        WatchRequests();

        // Act
        await PublicPageLink().ClickAsync();
        await PublicPageHeading().WaitForAsync(LongWait);

        // Assert
        Page.Url.ShouldBe($"{Fixture.FrontendBaseUrl}{PublicPath}");
        (await LogoutButton().IsVisibleAsync()).ShouldBeTrue();
        FetchesOf(PublicPath).ShouldBe(1);
        RequestsToAuthorize().ShouldBe(1);
    }

    /// <summary>
    /// On an address with a "#" the script's own full page load does nothing, and it asks again without an
    /// end.
    /// </summary>
    [Fact]
    public async Task Back_to_a_saved_row_in_a_tab_left_open_opens_the_list_signed_in()
    {
        // Arrange
        await SignInAsync(rememberMe: true);
        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}{ListAfterASave}");
        await PublicPageLink().ClickAsync();
        await PublicPageHeading().WaitForAsync(LongWait);
        await EndTheWebsiteSessionAsync();
        WatchRequests();

        // Act
        Task<IRequest> signInReturn = Page.WaitForRequestAsync(
            request => new Uri(request.Url).AbsolutePath == "/callback",
            new() { Timeout = 30_000 });
        await Page.GoBackAsync(new() { WaitUntil = WaitUntilState.Commit });
        await signInReturn;
        await PublicPageHeading().WaitForAsync(new() { State = WaitForSelectorState.Detached, Timeout = 30_000 });
        await LogoutButton().WaitForAsync(LongWait);

        // Assert
        new Uri(Page.Url).PathAndQuery.ShouldBe("/translations?pageSize=25");
        FetchesOf("/translations").ShouldBe(1);
        RequestsToAuthorize().ShouldBe(1);
    }

    public SilentSignInTests(PlaywrightStackFixture fixture) : base(fixture)
    {
    }

    private async Task SignInAsync(bool rememberMe)
    {
        TestUser user = TestUser.CreateRandom();
        await AuthActions.RegisterAsync(Page, Fixture, user);
        await AuthActions.ConfirmEmailAsync(Page, Fixture, user);
        await AuthActions.LoginAsync(Page, Fixture, user, rememberMe);
    }

    /// <summary>A closed browser keeps only the cookies with an end date. Playwright writes -1 for the others.</summary>
    private async Task ReopenTheBrowserAsync()
    {
        IReadOnlyList<BrowserContextCookiesResult> cookies = await Context.CookiesAsync();
        await Page.GotoAsync("about:blank");
        await Context.ClearCookiesAsync();
        await Context.AddCookiesAsync(cookies
            .Where(cookie => cookie.Expires > 0)
            .Select(cookie => new Cookie
            {
                Name = cookie.Name,
                Value = cookie.Value,
                Domain = cookie.Domain,
                Path = cookie.Path,
                Expires = cookie.Expires,
                HttpOnly = cookie.HttpOnly,
                Secure = cookie.Secure,
                SameSite = cookie.SameSite
            }));
    }

    /// <summary>The website's session lives 8 hours, so deleting its cookie stands for a night away.</summary>
    private Task EndTheWebsiteSessionAsync() =>
        Context.ClearCookiesAsync(new() { NameRegex = WebsiteSessionCookieName() });

    private void WatchRequests() =>
        Page.Request += (_, request) => _requests.Enqueue(request);

    private int RequestsToTheSignInServer() =>
        _requests.Count(request => request.Url.StartsWith(Fixture.AuthBaseUrl, StringComparison.Ordinal));

    private int RequestsToAuthorize() =>
        _requests.Count(request => request.Url.StartsWith($"{Fixture.AuthBaseUrl}{AuthorizePath}", StringComparison.Ordinal));

    private int FetchesOf(string path) =>
        _requests.Count(request => request.ResourceType == "fetch" && new Uri(request.Url).AbsolutePath == path);

    private ILocator LogoutButton() =>
        Page.GetByRole(AriaRole.Button, new() { Name = Buttons.Logout, Exact = true });

    private ILocator LoginLink() =>
        Page.GetByRole(AriaRole.Link, new() { Name = Links.Login, Exact = true });

    private ILocator PublicPageLink() =>
        Page.Locator($"footer a[href='{PublicPath}']").First;

    private ILocator PublicPageHeading() =>
        Page.GetByRole(AriaRole.Heading, new() { Name = PublicPageTitle, Level = 1 });

    [GeneratedRegex(@"^\.lotrokoniecdev\.auth")]
    private static partial Regex WebsiteSessionCookieName();
}

using System.Text.RegularExpressions;
using LotroKoniecDev.Frontend.E2E.Tests.Infrastructure;
using Microsoft.Playwright;
using Shouldly;

namespace LotroKoniecDev.Frontend.E2E.Tests.Flows;

/// <summary>
/// #1578: the sign-in server accepted the user, but the website can no longer match the return. The user
/// still ends signed in on the page they wanted, with no second password.
/// </summary>
public sealed partial class LostSignInTests : E2ETestBase
{
    private const string WantedPath = "/account";
    private const string CallbackPath = "/callback";
    private const string SessionCookieName = ".lotrokoniecdev.auth";

    private static readonly LocatorWaitForOptions LongWait = new() { Timeout = 30_000 };

    /// <summary>The cookie lives 15 minutes, so deleting it stands for a sign-in page left open longer.</summary>
    [Fact]
    public async Task A_sign_in_page_left_open_too_long_ends_signed_in_on_the_wanted_page()
    {
        // Arrange
        TestUser user = await CreateConfirmedUserAsync();
        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}{WantedPath}");
        await Page.GetByLabel(FieldLabels.Email).WaitForAsync(LongWait);
        await Context.ClearCookiesAsync(new() { NameRegex = CorrelationCookieName() });

        // Act
        await SubmitLoginFormAsync(user);
        await Page.GetByRole(AriaRole.Button, new() { Name = Buttons.Logout, Exact = true }).WaitForAsync(LongWait);

        // Assert
        Page.Url.ShouldBe($"{Fixture.FrontendBaseUrl}{WantedPath}");
        CspViolations.ShouldBeEmpty();
    }

    [Fact]
    public async Task A_replayed_return_takes_a_signed_in_user_to_the_wanted_page()
    {
        // Arrange
        string returnAddress = await SignInAndReadTheReturnAddressAsync();
        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}/");

        // Act
        await Page.GotoAsync(returnAddress);

        // Assert
        Page.Url.ShouldBe($"{Fixture.FrontendBaseUrl}{WantedPath}");
        (await Page.GetByRole(AriaRole.Button, new() { Name = Buttons.Logout, Exact = true }).IsVisibleAsync()).ShouldBeTrue();
    }

    [Fact]
    public async Task A_replayed_return_after_the_website_session_ended_signs_in_again_with_no_password()
    {
        // Arrange
        string returnAddress = await SignInAndReadTheReturnAddressAsync();
        await Context.ClearCookiesAsync(new() { Name = SessionCookieName });

        // Act
        await Page.GotoAsync(returnAddress);

        // Assert
        Page.Url.ShouldBe($"{Fixture.FrontendBaseUrl}{WantedPath}");
        (await Page.GetByRole(AriaRole.Button, new() { Name = Buttons.Logout, Exact = true }).IsVisibleAsync()).ShouldBeTrue();
    }

    public LostSignInTests(PlaywrightStackFixture fixture) : base(fixture)
    {
    }

    private async Task<TestUser> CreateConfirmedUserAsync()
    {
        TestUser user = TestUser.CreateRandom();
        await AuthActions.RegisterAsync(Page, Fixture, user);
        await AuthActions.CompleteRegistrationAsync(Page, Fixture, user);
        return user;
    }

    private async Task<string> SignInAndReadTheReturnAddressAsync()
    {
        TestUser user = await CreateConfirmedUserAsync();
        await Page.GotoAsync($"{Fixture.FrontendBaseUrl}{WantedPath}");
        Task<IRequest> signInReturn = Page.WaitForRequestAsync(
            request => new Uri(request.Url).AbsolutePath == CallbackPath,
            new() { Timeout = 30_000 });
        await SubmitLoginFormAsync(user);
        string returnAddress = (await signInReturn).Url;
        await Page.GetByRole(AriaRole.Button, new() { Name = Buttons.Logout, Exact = true }).WaitForAsync(LongWait);
        return returnAddress;
    }

    private async Task SubmitLoginFormAsync(TestUser user)
    {
        await Page.GetByLabel(FieldLabels.Email).FillAsync(user.Email);
        await Page.GetByLabel(FieldLabels.Password, new() { Exact = true }).FillAsync(user.Password);
        await Page.GetByRole(AriaRole.Button, new() { Name = Buttons.Login, Exact = true }).ClickAsync();
    }

    [GeneratedRegex(@"^\.AspNetCore\.Correlation\.")]
    private static partial Regex CorrelationCookieName();
}

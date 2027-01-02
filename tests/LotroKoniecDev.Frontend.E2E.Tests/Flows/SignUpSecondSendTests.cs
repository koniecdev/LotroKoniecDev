using LotroKoniecDev.Frontend.E2E.Tests.Infrastructure;
using Microsoft.Playwright;
using Shouldly;

namespace LotroKoniecDev.Frontend.E2E.Tests.Flows;

/// <summary>
/// #1877: a double click, a reload or Back on either step of the sign-up sends the form once, and nobody reads
/// that the name of the account they just made is taken. Each flow signs up its own person.
/// </summary>
public sealed class SignUpSecondSendTests : E2ETestBase
{
    private const string RegisterPath = "/Account/Register";
    private const string UsernameTakenText = "Ta nazwa użytkownika jest już zajęta";

    /// <summary>
    /// Long enough that the first request is still open when the second click lands.
    /// </summary>
    private static readonly TimeSpan AnswerDelay = TimeSpan.FromSeconds(2);

    private static readonly LocatorWaitForOptions LongWait = new() { Timeout = 30_000 };

    [Fact]
    public async Task Double_click_and_reload_on_the_sign_up_form_send_it_once()
    {
        // Arrange
        TestUser user = TestUser.CreateRandom();
        await Page.GotoAsync(Fixture.AuthBaseUrl + RegisterPath);
        await AuthActions.FillRegisterFormAsync(Page, user);
        PostWatch posts = await PostWatch.HoldAnswersAsync(Page, RegisterPath, AnswerDelay);
        ILocator success = Page.GetByTestId(TestIds.RegisterSuccess);

        // Act
        await Page.GetByTestId("register-submit").ClickTwiceLikeAPersonAsync();
        await success.Or(Page.GetByRole(AriaRole.Alert)).First.WaitForAsync(LongWait);
        IResponse? reload = await Page.ReloadAsync();
        await success.Or(Page.GetByRole(AriaRole.Alert)).First.WaitForAsync(LongWait);

        // Assert
        reload.ShouldNotBeNull().Request.Method.ShouldBe("GET");
        posts.PostsTo(RegisterPath).ShouldBe(1);
        posts.RouteFailures.ShouldBeEmpty();
        (await success.CountAsync()).ShouldBe(1);
        CspViolations.ShouldBeEmpty();
    }

    [Fact]
    public async Task Back_from_the_check_your_inbox_view_shows_a_ready_form_and_sends_nothing()
    {
        // Arrange
        TestUser user = TestUser.CreateRandom();
        PostWatch posts = PostWatch.StartCounting(Page);
        await AuthActions.RegisterAsync(Page, Fixture, user);

        // Act
        await Page.GoBackAsync();
        ILocator button = Page.GetByTestId("register-submit");
        await button.WaitForAsync(LongWait);

        // Assert
        posts.PostsTo(RegisterPath).ShouldBe(1);
        (await button.IsDisabledAsync()).ShouldBeFalse();
        (await button.InnerTextAsync()).ShouldContain(Buttons.Register);
        CspViolations.ShouldBeEmpty();
    }

    [Fact]
    public async Task Double_click_and_reload_on_the_page_behind_the_link_make_one_account_and_show_it_as_done()
    {
        // Arrange
        TestUser user = await OpenTheMailedLinkAsync();
        await AuthActions.FillCompleteRegistrationFormAsync(Page, user);
        PostWatch posts = await PostWatch.HoldAnswersAsync(
            Page, AuthActions.CompleteRegistrationPath, AnswerDelay);
        ILocator success = Page.GetByTestId(TestIds.CompleteRegistrationSuccess);

        // Act
        await Page.GetByTestId("complete-registration-submit").ClickTwiceLikeAPersonAsync();
        await success.Or(Page.GetByRole(AriaRole.Alert)).First.WaitForAsync(LongWait);
        IResponse? reload = await Page.ReloadAsync();
        await success.Or(Page.GetByRole(AriaRole.Alert)).First.WaitForAsync(LongWait);

        // Assert
        reload.ShouldNotBeNull().Request.Method.ShouldBe("GET");
        posts.PostsTo(AuthActions.CompleteRegistrationPath).ShouldBe(1);
        posts.RouteFailures.ShouldBeEmpty();
        (await success.CountAsync()).ShouldBe(1);
        CspViolations.ShouldBeEmpty();
    }

    [Fact]
    public async Task Back_from_the_done_view_and_the_same_link_in_a_new_tab_say_that_the_account_exists()
    {
        // Arrange
        TestUser user = await OpenTheMailedLinkAsync();
        string link = Page.Url;
        await AuthActions.FillCompleteRegistrationFormAsync(Page, user);
        PostWatch posts = PostWatch.StartCounting(Page);
        await Page.GetByTestId("complete-registration-submit").ClickAsync();
        await Page.GetByTestId(TestIds.CompleteRegistrationSuccess).WaitForAsync(LongWait);

        // Act
        await Page.GoBackAsync();
        await Page.GetByTestId(TestIds.CompleteRegistrationAccountExists).WaitForAsync(LongWait);
        IPage secondTab = await Context.NewPageAsync();
        await secondTab.GotoAsync(link);

        // Assert
        (await Page.GetByTestId("complete-registration-form").CountAsync()).ShouldBe(0);
        (await Page.GetByText(UsernameTakenText).CountAsync()).ShouldBe(0);
        (await secondTab.GetByTestId(TestIds.CompleteRegistrationAccountExists).CountAsync()).ShouldBe(1);
        posts.PostsTo(AuthActions.CompleteRegistrationPath).ShouldBe(1);
        CspViolations.ShouldBeEmpty();
    }

    public SignUpSecondSendTests(PlaywrightStackFixture fixture) : base(fixture)
    {
    }

    private async Task<TestUser> OpenTheMailedLinkAsync()
    {
        TestUser user = TestUser.CreateRandom();
        await AuthActions.RegisterAsync(Page, Fixture, user);
        await Page.GotoAsync(await AuthActions.WaitForRegistrationLinkAsync(Fixture, user));
        return user;
    }
}

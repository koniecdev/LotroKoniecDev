using System.Reflection;
using AngleSharp.Dom;
using Bunit.TestDoubles;
using LotroKoniecDev.Frontend.Components.Pages.Install;
using LotroKoniecDev.Frontend.Settings;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.Extensions.DependencyInjection;
using InstallComponent = LotroKoniecDev.Frontend.Components.Pages.Install.Install;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.Install;

/// <summary>
/// The install page (#1650): one download button, the three things Polish law wants a player to read before
/// the install (PKE art. 399 ust. 4, decision 4 of 2026-12-15), and the whole guide.
/// </summary>
public sealed class InstallTests : BunitContext
{
    [Fact]
    public void Install_IsAnonymousByContract()
    {
        // Players read it before they have any account.
        typeof(InstallComponent).GetCustomAttribute<AllowAnonymousAttribute>().ShouldNotBeNull();
    }

    [Fact]
    public void Render_DownloadButton_IsAPlainLinkToTheDownloadRoute()
    {
        // No download attribute: the browser would save the notice page as a file when nothing can be offered.
        // Enhanced navigation off: it would fetch the installer behind the page and leave the route in the
        // address bar.
        IRenderedComponent<InstallComponent> component = Render<InstallComponent>();

        IElement button = component.Find("#pobierz a.btn-primary");
        button.GetAttribute("href").ShouldBe(InstallEndpointsExtensions.DownloadPath);
        button.GetAttribute("data-enhance-nav").ShouldBe("false");
        button.HasAttribute("download").ShouldBeFalse();
        button.TextContent.Trim().ShouldBe("Pobierz instalator");
        component.FindAll("form").ShouldBeEmpty();
    }

    [Fact]
    public void Render_Always_LinksNowhereOnGitHubOrToTheReadme()
    {
        IRenderedComponent<InstallComponent> component = Render<InstallComponent>();

        component.FindAll("a")
            .Select(link => link.GetAttribute("href") ?? string.Empty)
            .ShouldAllBe(href => !href.Contains("github", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Render_NextToTheButton_SaysTheAppUpdatesItselfWithNoQuestion()
    {
        IRenderedComponent<InstallComponent> component = Render<InstallComponent>();

        string text = component.Find("#pobierz #aktualizacje").TextContent;
        text.ShouldContain("aktualizuje się sama");
        text.ShouldContain("bez pytania");
    }

    [Fact]
    public void Render_NextToTheButton_LinksThePrivacyPolicysDesktopAppSectionOnTheSignInServer()
    {
        IRenderedComponent<InstallComponent> component = Render<InstallComponent>();

        IElement link = component.Find("#pobierz #prywatnosc a");
        link.GetAttribute("href").ShouldBe("https://localhost:5003/Account/PrivacyPolicy#desktop-app");
    }

    [Fact]
    public void Render_NextToTheButton_SaysHowToRemoveTheAppAndThatItsDataStays()
    {
        // The data and updates folders stay on the PC, so the text must not promise that everything goes.
        IRenderedComponent<InstallComponent> component = Render<InstallComponent>();

        string text = component.Find("#pobierz #usuwanie").TextContent;
        text.ShouldContain("ustawieniach Windows");
        text.ShouldContain("data");
        text.ShouldContain("updates");
        text.ShouldContain(@"%LOCALAPPDATA%\Programs\LotroPoPolsku");
        text.ShouldContain("zostają");
    }

    [Fact]
    public void Render_Guide_TellsWhatToDoWithTheSmartScreenWarningAndWhichPublisherToExpect()
    {
        IRenderedComponent<InstallComponent> component = Render<InstallComponent>();

        string text = component.Find("#instrukcja").TextContent;
        text.ShouldContain("„Więcej informacji” (More info)");
        text.ShouldContain("„Wydawca” (Publisher)");
        text.ShouldContain("„Uruchom mimo to” (Run anyway)");
        component.Find("#wydawca").TextContent.ShouldBe("Open Source Developer Artur Stanisław Koniec");
        text.ShouldContain("nie uruchamiaj pliku");
    }

    [Fact]
    public void Render_Guide_TellsHowToPickTheGameFolderByHand()
    {
        IRenderedComponent<InstallComponent> component = Render<InstallComponent>();

        string text = component.Find("#instrukcja").TextContent;
        text.ShouldContain("„Wybierz folder gry…”");
        text.ShouldContain("client_local_English.dat");
    }

    [Fact]
    public void Render_Guide_GoesFromTheDownloadToGraj()
    {
        IRenderedComponent<InstallComponent> component = Render<InstallComponent>();

        component.FindAll("#instrukcja .steps li strong")
            .Select(step => step.TextContent)
            .ShouldBe(
            [
                "Pobierz instalator",
                "Jeśli przeglądarka ostrzega",
                "Jeśli Windows ostrzega",
                "Zainstaluj",
                "Pierwsze uruchomienie",
                "Kliknij „Graj”"
            ]);
    }

    [Fact]
    public void Render_PlainVisit_ShowsNoNotice()
    {
        IRenderedComponent<InstallComponent> component = Render<InstallComponent>();

        component.FindAll("[role=alert]").ShouldBeEmpty();
    }

    [Fact]
    public void Render_AfterTheDownloadFoundNothing_ShowsThePolishNoticeAboveTheButton()
    {
        Navigation().NavigateTo($"{InstallEndpointsExtensions.PagePath}?pobieranie=niedostepne");

        IRenderedComponent<InstallComponent> component = Render<InstallComponent>();

        IElement notice = component.Find("#pobierz [role=alert]");
        notice.TextContent.ShouldContain("Spróbuj ponownie za kilka minut");
        notice.QuerySelector(".dot").ShouldNotBeNull();
        component.FindAll("#pobierz a.btn-primary").ShouldHaveSingleItem();
    }

    [Theory]
    [InlineData("?pobieranie=")]
    [InlineData("?pobieranie=NIEDOSTEPNE")]
    [InlineData("?pobieranie=<script>")]
    [InlineData("?inne=niedostepne")]
    public void Render_AnyOtherQuery_ShowsNoNotice(string query)
    {
        Navigation().NavigateTo($"{InstallEndpointsExtensions.PagePath}{query}");

        IRenderedComponent<InstallComponent> component = Render<InstallComponent>();

        component.FindAll("[role=alert]").ShouldBeEmpty();
    }

    public InstallTests()
    {
        Services.AddSingleton(Microsoft.Extensions.Options.Options.Create(new AuthSystemSettings
        {
            BaseUrl = "https://localhost:5003/",
            Authority = "https://localhost:5003",
            ClientId = "lotrokoniecdev-web",
            CallbackPath = "/callback",
            SignedOutCallbackPath = "/signout-callback-oidc",
            Scopes = ["openid", "profile", "api"]
        }));
    }

    private BunitNavigationManager Navigation() =>
        (BunitNavigationManager)Services.GetRequiredService<NavigationManager>();
}

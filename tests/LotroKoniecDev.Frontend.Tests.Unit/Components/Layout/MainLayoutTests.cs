using AngleSharp.Dom;
using LotroKoniecDev.Frontend.Components.Layout;
using LotroKoniecDev.Frontend.Infrastructure.Auth.DeadSession;
using LotroKoniecDev.Frontend.Settings;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Layout;

/// <summary>
/// The footer on every page. It must reach the terms and the privacy policy the auth server hosts, or the
/// app quietly stops meeting Art. 13 (LEGAL-05). The Discord link is how visitors find the community
/// (#1340). The risk note sits here, so every page carries it (LEGAL-12, #1575).
/// </summary>
public sealed class MainLayoutTests : BunitContext
{
    private readonly ISessionExpiryNotice _sessionExpiryNotice = Substitute.For<ISessionExpiryNotice>();

    public MainLayoutTests()
    {
        Services.AddAntiforgery();
        Services.AddSingleton(_sessionExpiryNotice);

        IHttpContextAccessor accessor = Substitute.For<IHttpContextAccessor>();
        accessor.HttpContext.Returns(new DefaultHttpContext());
        Services.AddSingleton(accessor);

        Services.AddSingleton(Microsoft.Extensions.Options.Options.Create(new AuthSystemSettings
        {
            BaseUrl = "https://localhost:5003/",
            Authority = "https://localhost:5003",
            ClientId = "lotrokoniecdev-web",
            CallbackPath = "/callback",
            SignedOutCallbackPath = "/signout-callback-oidc",
            Scopes = ["openid", "profile", "api"]
        }));

        AddAuthorization().SetNotAuthorized();
    }

    [Fact]
    public void Render_Footer_LinksTheTermsOfService()
    {
        IRenderedComponent<MainLayout> component = RenderMainLayout();

        IElement termsLink = component.Find("footer .foot-links a[href='/regulamin']");
        termsLink.TextContent.ShouldBe("Regulamin");
    }

    [Fact]
    public void Render_Footer_LinksTheAuthServerPrivacyPolicyFromSettings()
    {
        IRenderedComponent<MainLayout> component = RenderMainLayout();

        IElement policyLink = component.FindAll("footer .foot-links a[target=_blank]")
            .Single(link => link.TextContent == "Polityka prywatności");
        policyLink.GetAttribute("href").ShouldBe("https://localhost:5003/Account/PrivacyPolicy");
        policyLink.GetAttribute("rel").ShouldBe("noopener");
    }

    [Fact]
    public void Render_Footer_LinksTheDiscordInviteInANewTab()
    {
        IRenderedComponent<MainLayout> component = RenderMainLayout();

        IElement discordLink = component.Find("footer .foot-links a[href='https://discord.gg/sncXwa64Ex']");
        discordLink.GetAttribute("target").ShouldBe("_blank");
        discordLink.GetAttribute("rel").ShouldBe("noopener");
        discordLink.TextContent.ShouldBe("Discord");
    }

    [Fact]
    public void Render_Footer_ShowsTheNonAffiliationTrademarkLine()
    {
        IRenderedComponent<MainLayout> component = RenderMainLayout();

        IElement legalLine = component.Find("footer .foot-legal");
        legalLine.TextContent.ShouldBe(
            "Nieoficjalny, niekomercyjny projekt fanowski — niepowiązany ze Standing Stone Games " +
            "ani Middle-earth Enterprises. The Lord of the Rings Online™ oraz nazwy postaci, " +
            "przedmiotów, wydarzeń i miejsc są znakami towarowymi Middle-earth Enterprises, LLC.");
    }

    [Fact]
    public void Render_Footer_CreditsTheArtistOfTheLogoAndTheBanner()
    {
        IRenderedComponent<MainLayout> component = RenderMainLayout();

        component.Find("footer .foot-credit").TextContent.ShouldBe("Logo i grafiki: MoFin");
    }

    [Fact]
    public void Render_Footer_ShowsTheRiskNoteWithItsTermsLink()
    {
        IRenderedComponent<MainLayout> component = RenderMainLayout();

        IElement riskNote = component.Find("footer .risk-note");
        riskNote.TextContent.ShouldBe(
            "Spolszczenie modyfikuje pliki gry — formalnie regulamin LOTRO nie przewiduje takich " +
            "modyfikacji, choć przez ponad dekadę działania analogicznych projektów (rosyjskiego i " +
            "hiszpańskiego) nie odnotowano za nie banów. Korzystasz na własną odpowiedzialność. " +
            "Szczegóły w regulaminie.");
        riskNote.QuerySelector("a[href='/regulamin']").ShouldNotBeNull().TextContent.ShouldBe("regulaminie");
    }

    [Fact]
    public void Render_Footer_PutsTheRiskNoteAfterTheTrademarkLine()
    {
        IRenderedComponent<MainLayout> component = RenderMainLayout();

        component.Find("footer .risk-note").PreviousElementSibling.ShouldNotBeNull()
            .ClassList.ShouldContain("foot-legal");
    }

    [Fact]
    public void Render_Footer_CreditsLotroCompanionForTheCatalogDataUnderTheRiskNote()
    {
        IRenderedComponent<MainLayout> component = RenderMainLayout();

        IElement credit = component.Find("footer .foot-data-credit");
        credit.TextContent.ShouldBe("Dane o strukturze katalogu: LOTRO Companion");
        credit.PreviousElementSibling.ShouldNotBeNull().ClassList.ShouldContain("risk-note");
        IElement link = credit.QuerySelectorAll("a").ShouldHaveSingleItem();
        link.TextContent.ShouldBe("LOTRO Companion");
        link.GetAttribute("href").ShouldBe("https://github.com/LotroCompanion/lotro-companion");
        link.GetAttribute("target").ShouldBe("_blank");
        link.GetAttribute("rel").ShouldBe("noopener");
    }

    [Fact]
    public void Render_Footer_LinksTheRepositoryInANewTab()
    {
        IRenderedComponent<MainLayout> component = RenderMainLayout();

        IElement repositoryLink = component.Find(
            "footer .foot-links a[href='https://github.com/koniecdev/LotroKoniecDev']");
        repositoryLink.TextContent.ShouldBe("GitHub");
        repositoryLink.GetAttribute("target").ShouldBe("_blank");
        repositoryLink.GetAttribute("rel").ShouldBe("noopener");
    }

    [Theory]
    [InlineData(0, "Projekt", new[] { "GitHub", "Discord" })]
    [InlineData(1, "Informacje", new[] { "Regulamin", "Polityka prywatności" })]
    public void Render_Footer_GroupsTheLinksUnderTheirColumnHeading(int column, string heading, string[] links)
    {
        IRenderedComponent<MainLayout> component = RenderMainLayout();

        IElement footerColumn = component.FindAll("footer .foot-column")[column];
        footerColumn.QuerySelector(".foot-heading").ShouldNotBeNull().TextContent.ShouldBe(heading);
        footerColumn.QuerySelectorAll(".foot-links a").Select(link => link.TextContent).ToArray().ShouldBe(links);
    }

    [Fact]
    public void Render_Footer_PutsTheCopyrightLeftAndTheArtistRightInTheBottomRow()
    {
        IRenderedComponent<MainLayout> component = RenderMainLayout();

        IElement bottomRow = component.Find("footer .foot-bottom");
        bottomRow.Children.Length.ShouldBe(2);
        bottomRow.Children[0].TextContent.ShouldMatch(@"^© \d{4} lotro-translator\.pl$");
        bottomRow.Children[1].ClassList.ShouldContain("foot-credit");
    }

    [Fact]
    public void Render_Body_IsRenderedInsideMain()
    {
        IRenderedComponent<MainLayout> component = RenderMainLayout();

        component.Find("main").TextContent.ShouldContain("page-body");
    }

    [Fact]
    public void Render_Footer_LinksTheSrodziemieWikiInANewTabUnderTheCooperationHeading()
    {
        IRenderedComponent<MainLayout> component = RenderMainLayout();

        IElement footerColumn = component.FindAll("footer .foot-column")[2];
        footerColumn.QuerySelector(".foot-heading").ShouldNotBeNull().TextContent.ShouldBe("Współpraca");
        IElement wikiLink = footerColumn.QuerySelectorAll(".foot-links a").ShouldHaveSingleItem();
        wikiLink.GetAttribute("href").ShouldBe("https://lotr.fandom.com/pl");
        wikiLink.GetAttribute("target").ShouldBe("_blank");
        wikiLink.GetAttribute("rel").ShouldBe("noopener");
    }

    [Fact]
    public void Render_Footer_ShowsTheSrodziemieWikiLogoAsTheWholeLink()
    {
        IRenderedComponent<MainLayout> component = RenderMainLayout();

        IElement wikiLink = component.Find("footer .foot-links a[href='https://lotr.fandom.com/pl']");
        wikiLink.TextContent.Trim().ShouldBeEmpty();
        IElement logo = wikiLink.QuerySelectorAll("img").ShouldHaveSingleItem();
        logo.GetAttribute("src").ShouldBe("srodziemie-wiki-wordmark.png");
        logo.GetAttribute("alt").ShouldBe("Śródziemie Wiki");
        logo.GetAttribute("width").ShouldBe("250");
        logo.GetAttribute("height").ShouldBe("65");
    }

    private IRenderedComponent<MainLayout> RenderMainLayout() =>
        Render<MainLayout>(parameters => parameters
            .Add(layout => layout.Body, builder => builder.AddContent(0, "page-body")));
}

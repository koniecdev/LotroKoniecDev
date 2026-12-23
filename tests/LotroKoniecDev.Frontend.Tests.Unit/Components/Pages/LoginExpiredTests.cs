using System.Reflection;
using AngleSharp.Dom;
using LotroKoniecDev.Frontend.Components.Pages;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Components;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages;

/// <summary>The owner approved the wording (#1578).</summary>
public sealed class LoginExpiredTests : BunitContext
{
    [Fact]
    public void LoginExpired_IsAnonymousByContract()
    {
        typeof(LoginExpired).GetCustomAttribute<AllowAnonymousAttribute>().ShouldNotBeNull();
    }

    [Fact]
    public void Render_ShowsTheApprovedTextsAndNoErrorNumber()
    {
        IRenderedComponent<LoginExpired> page = Render<LoginExpired>();

        page.Find("h1").TextContent.ShouldBe("Logowanie trwało za długo");
        page.Find(".status-desc").TextContent.ShouldBe(
            "Strona logowania była otwarta zbyt długo albo link do logowania jest już nieaktualny. Zaloguj się jeszcze raz.");
        page.FindAll(".status-code").ShouldBeEmpty();
        page.FindAll(".status-actions a").Select(link => link.TextContent)
            .ShouldBe(["Zaloguj się jeszcze raz", "Wróć na stronę główną"]);
        page.Find("a.btn-ghost").GetAttribute("href").ShouldBe("/");
    }

    [Theory]
    [InlineData("", "%2F")]
    [InlineData("?returnUrl=%2Feditor%2F1%3Fsaved%3Dtrue%26x%3D%2523", "%2Feditor%2F1%3Fsaved%3Dtrue%26x%3D%2523")]
    [InlineData("?returnUrl=https%3A%2F%2Fevil.example%2F", "%2F")]
    [InlineData("?returnUrl=%2F%2Fevil.example%2F", "%2F")]
    public void Render_TheSignInLink_CarriesOnlyALocalReturnAddress(string query, string expectedReturnUrl)
    {
        Services.GetRequiredService<NavigationManager>().NavigateTo($"/auth/login-expired{query}");

        IRenderedComponent<LoginExpired> page = Render<LoginExpired>();

        page.Find("a.btn-primary").GetAttribute("href").ShouldBe($"/auth/login?returnUrl={expectedReturnUrl}");
    }
}

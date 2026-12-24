using AngleSharp.Dom;
using LotroKoniecDev.Frontend.Components.Pages.Dashboard;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients.TranslationSystemHttpClients;
using LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.Discovery;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using Microsoft.Extensions.DependencyInjection;
using NSubstitute;
using DashboardComponent = LotroKoniecDev.Frontend.Components.Pages.Dashboard.Dashboard;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.Dashboard;

public sealed class DashboardTests : BunitContext
{
    private readonly ITranslationSystemClient _client = Substitute.For<ITranslationSystemClient>();

    [Fact]
    public void Render_WithRowsThatHaveNothingToTranslate_ShowsThemOnTheirOwnLineOutsideTheProgressNumbers()
    {
        // Arrange
        _client
            .GetApiResultAsync<TranslationStatsResponse>(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(ApiResult.Success(new TranslationStatsResponse(
                Total: 200, Translated: 150, Approved: 80, Remaining: 120, NothingToTranslate: 57)));

        // Act
        IRenderedComponent<DashboardComponent> component = Render<DashboardComponent>();

        // Assert
        IElement line = component.Find(".stats-grid + .progress-caption");
        line.TextContent.Trim().ShouldBe("Nie do tłumaczenia: 57");
        component.FindAll(".stat-tile .lbl").Select(label => label.TextContent)
            .ShouldBe(["Do tłumaczenia", "Przetłumaczone", "Zatwierdzone", "Pozostałe"]);
        component.FindAll(".stat-tile .num").Select(number => number.TextContent).ShouldBe(["200", "150", "80", "120"]);
        component.Find(".panel .progress-caption").TextContent.Trim().ShouldBe("40% zatwierdzone (80 z 200)");
    }

    public DashboardTests()
    {
        Services.AddSingleton(_client);
        Services.AddSingleton(StubDiscoveryCache.AdvertisingGet(Rels.TranslationStats));
        Services.AddScoped<DashboardStatsLoader>();
    }
}

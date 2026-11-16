using System.Net;
using System.Text.Json;
using LotroKoniecDev.AuthSystem.Contracts.Features.SecurityEvents;
using LotroKoniecDev.AuthSystem.Contracts.Hateoas;
using LotroKoniecDev.Frontend.Components.Pages.SecurityEvents;
using LotroKoniecDev.Frontend.Infrastructure.Discovery;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients.AuthSystemHttpClients;
using LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.HttpClients;
using LotroKoniecDev.Hateoas.Abstractions;
using Microsoft.AspNetCore.Mvc;
using NSubstitute;
using AuthDiscoveryResponse = LotroKoniecDev.AuthSystem.Contracts.Discovery.DiscoveryResponse;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.SecurityEvents;

/// <summary>
/// The search follows the admin-only rel the sign-in server offers, never a role claim (ADR-0040).
/// </summary>
public sealed class SecurityEventsLoaderTests
{
    private const string BaseUrl = "https://localhost:5003/";
    private const string SearchHref = "advertised/security-events";

    private readonly IDiscoveryCache _discoveryCache = Substitute.For<IDiscoveryCache>();

    [Fact]
    public async Task ResolveSearchHrefAsync_WhenDiscoveryFails_PassesTheProblemThrough()
    {
        _discoveryCache.GetAuthSystemDiscoveryAsync(Arg.Any<CancellationToken>())
            .Returns(ApiResult.Failure<AuthDiscoveryResponse>(new ProblemDetails { Status = 503 }));
        SecurityEventsLoader loader = CreateLoader(StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, "{}"));

        ApiResult<string> result = await loader.ResolveSearchHrefAsync();

        result.ProblemDetails.ShouldNotBeNull().Status.ShouldBe(503);
    }

    [Fact]
    public async Task ResolveSearchHrefAsync_WhenTheRelIsMissing_RefusesWith403()
    {
        StubDiscovery([new LinkDto("auth/account/data-export", Rels.ExportAccountData, "GET")]);
        SecurityEventsLoader loader = CreateLoader(StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, "{}"));

        ApiResult<string> result = await loader.ResolveSearchHrefAsync();

        result.IsFailure.ShouldBeTrue();
        result.ProblemDetails!.Status.ShouldBe(403);
    }

    [Fact]
    public async Task ResolveSearchHrefAsync_WhenTheRelIsOffered_ReturnsItsHref()
    {
        StubDiscovery([new LinkDto(SearchHref, Rels.SecurityEvents, "POST")]);
        SecurityEventsLoader loader = CreateLoader(StubHttpMessageHandler.RespondWith(HttpStatusCode.OK, "{}"));

        ApiResult<string> result = await loader.ResolveSearchHrefAsync();

        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldBe(SearchHref);
    }

    [Fact]
    public async Task SearchAsync_PostsTheSearchToTheGivenHrefAndReadsThePage()
    {
        SecurityEventsResponse page = new(
            Guid.NewGuid(), "frodo", "frodo@shire.me",
            [new SecurityEventResponse(Guid.NewGuid(), DateTimeOffset.UtcNow, SecurityEventNames.Kinds.SignInSucceeded,
                SecurityEventNames.Actors.PasswordHolder, "203.0.113.5", "Mozilla/5.0", "f***@shire.me", null, null)],
            HasOlder: false);
        StubHttpMessageHandler handler = StubHttpMessageHandler.RespondWith(
            HttpStatusCode.OK, JsonSerializer.Serialize(page, new JsonSerializerOptions(JsonSerializerDefaults.Web)));
        SecurityEventsLoader loader = CreateLoader(handler);

        ApiResult<SecurityEventsResponse> result = await loader.SearchAsync(
            SearchHref, new SearchSecurityEventsRequest("frodo", HideSignIns: true));

        result.IsSuccess.ShouldBeTrue();
        result.Value.UserName.ShouldBe("frodo");
        result.Value.Events.ShouldHaveSingleItem().Kind.ShouldBe(SecurityEventNames.Kinds.SignInSucceeded);
        handler.LastRequest!.Method.ShouldBe(HttpMethod.Post);
        handler.LastRequest.RequestUri!.ToString().ShouldBe($"{BaseUrl}{SearchHref}");
        handler.LastRequestBody.ShouldNotBeNull().ShouldContain("\"hideSignIns\":true");
    }

    private void StubDiscovery(List<LinkDto> links)
    {
        AuthDiscoveryResponse discovery = new("LotroKoniecDev.AuthSystem") { Links = links };
        _discoveryCache.GetAuthSystemDiscoveryAsync(Arg.Any<CancellationToken>())
            .Returns(ApiResult.Success(discovery));
    }

    private SecurityEventsLoader CreateLoader(StubHttpMessageHandler handler)
    {
        HttpClient httpClient = new(handler) { BaseAddress = new Uri(BaseUrl) };
        return new SecurityEventsLoader(_discoveryCache, new AuthSystemClient(httpClient));
    }
}

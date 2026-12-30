using System.Net;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth.Account;
using LotroKoniecDev.Frontend.Components.Pages.Translations;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients.AuthSystemHttpClients;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients.TranslationSystemHttpClients;
using LotroKoniecDev.Frontend.Settings;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Polly.Timeout;

namespace LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.HttpClients;

/// <summary>
/// An endpoint that does not answer is paused alone (#1549). A plain 500, a cancelled call and a call that is
/// never retried pause nothing. The tests go through the real <c>AddHttpClients</c> registration, whose retries
/// wait on the real clock, so a test with retried calls takes a second or two.
/// </summary>
public sealed class HttpClientsCircuitBreakerTests
{
    private const string TranslationSystemBaseUrl = "https://tms.lotro.test/";
    private const string AuthBaseUrl = "https://auth.lotro.test/";
    private const string ListHref = TranslationSystemBaseUrl + "api/v1/translations";
    private const string RowHref = ListHref + "/3f2504e0-4f89-41d3-9a0c-0305e82c3301";
    private const string OtherRowHref = ListHref + "/3f2504e0-4f89-41d3-9a0c-0305e82c3302";

    /// <summary>Each one is sent three times, so together they pass the breaker's minimum number of calls.</summary>
    private const int FailingCalls = 4;

    private const int CallsPastTheBreakerThroughput =
        HttpClientsDependencyInjectionExtensions.CircuitBreakerMinimumThroughput + 2;

    private static readonly TranslationListQuery ListQuery = TranslationListQuery.From(search: "axe", status: null, page: 2);

    /// <summary>
    /// Every read whose failure a page shows as a short notice: the editor's panel of rows with the same
    /// English, the home page's progress box, the translation part of the account data download, the import
    /// page's version list, and the rows after a place, which „Zapisz i następny” and „Następny” ask for.
    /// </summary>
    public static TheoryData<string> OptionalReads => new()
    {
        RowHref + "/same-source-text",
        TranslationSystemBaseUrl + "api/v1/progress",
        TranslationSystemBaseUrl + "api/v1/translators/me/data-export",
        TranslationSystemBaseUrl + "api/v1/game-versions",
        ListQuery.ToApiUri(ListHref, "0,620756992,1002")
    };

    public static TheoryData<Exception> CallsWithNoAnswer => new()
    {
        new HttpRequestException(HttpRequestError.ConnectionError, "connection refused"),
        new TimeoutRejectedException()
    };

    [Theory]
    [MemberData(nameof(OptionalReads))]
    public async Task TranslationSystemClient_WhenAnOptionalReadDoesNotAnswer_StillSendsTheMainCalls(string optionalRead)
    {
        // Arrange
        FailingAddressHandler transport = new(optionalRead);
        await using ServiceProvider provider = BuildProvider(transport);
        ITranslationSystemClient client = provider.GetRequiredService<ITranslationSystemClient>();
        await Task.WhenAll(Enumerable.Range(0, FailingCalls).Select(_ => client.GetApiResultAsync<object>(optionalRead)));

        // Act
        ApiResult<object> row = await client.GetApiResultAsync<object>(RowHref);
        ApiResult<object> list = await client.GetApiResultAsync<object>(ListQuery.ToApiUri(ListHref));
        ApiResult save = await client.PutApiResultAsync(RowHref + "/translated-text", new { });
        ApiResult approve = await client.PostApiResultAsync(RowHref + "/approve", new { });

        // Assert
        row.IsSuccess.ShouldBeTrue();
        list.IsSuccess.ShouldBeTrue();
        save.IsSuccess.ShouldBeTrue();
        approve.IsSuccess.ShouldBeTrue();
        transport.FailureCount.ShouldBeGreaterThanOrEqualTo(
            HttpClientsDependencyInjectionExtensions.CircuitBreakerMinimumThroughput);
    }

    [Theory]
    [InlineData(HttpStatusCode.BadGateway)]
    [InlineData(HttpStatusCode.ServiceUnavailable)]
    [InlineData(HttpStatusCode.GatewayTimeout)]
    public async Task TranslationSystemClient_WhenAnEndpointIsNotAvailable_SendsNoCallForAnotherRowOfIt(HttpStatusCode answer)
    {
        // Arrange: only the first row's address fails, so a call for the other row would work if it was sent.
        FailingAddressHandler transport = new(RowHref, () => new HttpResponseMessage(answer));
        await using ServiceProvider provider = BuildProvider(transport);
        ITranslationSystemClient client = provider.GetRequiredService<ITranslationSystemClient>();
        await Task.WhenAll(Enumerable.Range(0, FailingCalls).Select(_ => client.GetApiResultAsync<object>(RowHref)));

        // Act
        ApiResult<object> otherRow = await client.GetApiResultAsync<object>(OtherRowHref);

        // Assert
        otherRow.IsFailure.ShouldBeTrue();
    }

    [Theory]
    [MemberData(nameof(CallsWithNoAnswer))]
    public async Task TranslationSystemClient_WhenCallsGetNoAnswer_SendsNoCallForAnotherRowOfTheEndpoint(Exception noAnswer)
    {
        // Arrange: only the first row's address fails, so a call for the other row would work if it was sent.
        FailingAddressHandler transport = new(RowHref, () => throw noAnswer);
        await using ServiceProvider provider = BuildProvider(transport);
        ITranslationSystemClient client = provider.GetRequiredService<ITranslationSystemClient>();
        await Task.WhenAll(Enumerable.Range(0, FailingCalls).Select(_ => client.GetApiResultAsync<object>(RowHref)));

        // Act
        ApiResult<object> otherRow = await client.GetApiResultAsync<object>(OtherRowHref);

        // Assert
        otherRow.IsFailure.ShouldBeTrue();
    }

    [Fact]
    public async Task TranslationSystemClient_WhenOneRowAlwaysAnswersAServerError_StillSendsTheSaveOfAnotherRow()
    {
        // Arrange
        FailingAddressHandler transport = new(
            RowHref + "/translated-text",
            () => new HttpResponseMessage(HttpStatusCode.InternalServerError));
        await using ServiceProvider provider = BuildProvider(transport);
        ITranslationSystemClient client = provider.GetRequiredService<ITranslationSystemClient>();
        await Task.WhenAll(Enumerable.Range(0, FailingCalls)
            .Select(_ => client.PutApiResultAsync(RowHref + "/translated-text", new { })));

        // Act
        ApiResult otherRow = await client.PutApiResultAsync(OtherRowHref + "/translated-text", new { });

        // Assert
        otherRow.IsSuccess.ShouldBeTrue();
        transport.FailureCount.ShouldBeGreaterThanOrEqualTo(
            HttpClientsDependencyInjectionExtensions.CircuitBreakerMinimumThroughput);
    }

    [Fact]
    public async Task TranslationSystemClient_WhenPagesCancelTheirCalls_StillSendsTheNextOne()
    {
        // Arrange: the transport ends each call as the real one does when its caller cancels it.
        CancellationTokenSource? page = null;
        FailingAddressHandler transport = new(RowHref, () =>
        {
            page!.Cancel();
            throw new TaskCanceledException();
        });
        await using ServiceProvider provider = BuildProvider(transport);
        ITranslationSystemClient client = provider.GetRequiredService<ITranslationSystemClient>();
        for (int call = 0; call < CallsPastTheBreakerThroughput; call++)
        {
            using (page = new CancellationTokenSource())
            {
                await client.GetApiResultAsync<object>(RowHref, page.Token);
            }
        }

        // Act
        ApiResult<object> otherRow = await client.GetApiResultAsync<object>(OtherRowHref);

        // Assert
        otherRow.IsSuccess.ShouldBeTrue();
        transport.FailureCount.ShouldBe(CallsPastTheBreakerThroughput);
    }

    [Fact]
    public async Task AuthSystemClient_WhenAnEndpointDoesNotAnswer_StillSendsTheOtherCalls()
    {
        // Arrange
        const string failingHref = AuthBaseUrl + "auth/admin/accounts";
        FailingAddressHandler transport = new(failingHref);
        await using ServiceProvider provider = BuildProvider(transport);
        IAuthSystemClient client = provider.GetRequiredService<IAuthSystemClient>();
        await Task.WhenAll(Enumerable.Range(0, FailingCalls).Select(_ => client.GetApiResultAsync<object>(failingHref)));

        // Act
        ApiResult<object> account = await client.GetApiResultAsync<object>(AuthBaseUrl + "auth/account/data-export");

        // Assert
        account.IsSuccess.ShouldBeTrue();
        transport.FailureCount.ShouldBeGreaterThanOrEqualTo(
            HttpClientsDependencyInjectionExtensions.CircuitBreakerMinimumThroughput);
    }

    [Fact]
    public async Task TranslationSystemClient_WhileAnEndpointIsPaused_StillSaysThatABodyIsTooLarge()
    {
        // Arrange: a refusal inside the resilience handler would be reported as an API that is not available.
        const string saveHref = RowHref + "/translated-text";
        FailingAddressHandler transport = new(saveHref);
        await using ServiceProvider provider = BuildProvider(transport);
        ITranslationSystemClient client = provider.GetRequiredService<ITranslationSystemClient>();
        await Task.WhenAll(Enumerable.Range(0, FailingCalls).Select(_ => client.PutApiResultAsync(saveHref, new { })));

        // Act
        ApiResult save = await client.PutApiResultAsync(saveHref, new { text = new string('a', 1024 * 1024) });

        // Assert
        save.ProblemDetails.ShouldNotBeNull().Status.ShouldBe((int)HttpStatusCode.RequestEntityTooLarge);
        transport.FailureCount.ShouldBeGreaterThanOrEqualTo(
            HttpClientsDependencyInjectionExtensions.CircuitBreakerMinimumThroughput);
    }

    [Fact]
    public async Task AuthSystemClient_WhileAnEndpointIsPaused_StillSaysThatABodyIsTooLarge()
    {
        // Arrange
        const string accountHref = AuthBaseUrl + "auth/account/change-email";
        FailingAddressHandler transport = new(accountHref);
        await using ServiceProvider provider = BuildProvider(transport);
        IAuthSystemClient client = provider.GetRequiredService<IAuthSystemClient>();
        await Task.WhenAll(Enumerable.Range(0, FailingCalls).Select(_ => client.PostApiResultAsync(accountHref, new { })));

        // Act
        ApiResult change = await client.PostApiResultAsync(accountHref, new { text = new string('a', 1024 * 1024) });

        // Assert
        change.ProblemDetails.ShouldNotBeNull().Status.ShouldBe((int)HttpStatusCode.RequestEntityTooLarge);
        transport.FailureCount.ShouldBeGreaterThanOrEqualTo(
            HttpClientsDependencyInjectionExtensions.CircuitBreakerMinimumThroughput);
    }

    [Fact]
    public async Task TranslationSystemClient_WhenAFillKeepsFailing_StillSendsEachOne()
    {
        // Arrange
        const string fillHref = RowHref + "/fill-identical";
        FailingAddressHandler transport = new(fillHref);
        await using ServiceProvider provider = BuildProvider(transport);
        ITranslationSystemClient client = provider.GetRequiredService<ITranslationSystemClient>();

        // Act
        for (int call = 0; call < CallsPastTheBreakerThroughput; call++)
        {
            await client.PostApiResultAsync<object>(fillHref, new FillIdenticalTranslationsRequest("Topór"));
        }

        // Assert
        transport.FailureCount.ShouldBe(CallsPastTheBreakerThroughput);
    }

    [Fact]
    public async Task TranslationSystemClient_WhenAnImportKeepsFailing_StillSendsEachOne()
    {
        // Arrange
        const string importHref = TranslationSystemBaseUrl + "api/v1/game-versions/3f2504e0-4f89-41d3-9a0c-0305e82c3301/import";
        FailingAddressHandler transport = new(importHref);
        await using ServiceProvider provider = BuildProvider(transport);
        ITranslationSystemClient client = provider.GetRequiredService<ITranslationSystemClient>();

        // Act
        for (int call = 0; call < CallsPastTheBreakerThroughput; call++)
        {
            using MultipartFormDataContent content = new();
            await client.SendMultipartApiResultAsync(HttpMethod.Post, importHref, content);
        }

        // Assert
        transport.FailureCount.ShouldBe(CallsPastTheBreakerThroughput);
    }

    [Fact]
    public async Task AuthSystemClient_WhenAPasswordConfirmationKeepsFailing_StillSendsEachOne()
    {
        // Arrange
        const string deleteHref = AuthBaseUrl + "auth/account/delete";
        FailingAddressHandler transport = new(deleteHref);
        await using ServiceProvider provider = BuildProvider(transport);
        IAuthSystemClient client = provider.GetRequiredService<IAuthSystemClient>();

        // Act
        for (int call = 0; call < CallsPastTheBreakerThroughput; call++)
        {
            await client.PostApiResultAsync(deleteHref, new DeleteAccountRequest("Correct-Horse-1!"));
        }

        // Assert
        transport.FailureCount.ShouldBe(CallsPastTheBreakerThroughput);
    }

    [Theory]
    [InlineData("GET", RowHref, "GET /api/v1/translations/{id}")]
    [InlineData("GET", OtherRowHref + "/same-source-text", "GET /api/v1/translations/{id}/same-source-text")]
    [InlineData("PUT", RowHref + "/translated-text", "PUT /api/v1/translations/{id}/translated-text")]
    [InlineData("POST", RowHref + "/fill-identical", "POST /api/v1/translations/{id}/fill-identical")]
    [InlineData("DELETE", RowHref + "/translated-text", "DELETE /api/v1/translations/{id}/translated-text")]
    [InlineData("GET", TranslationSystemBaseUrl + "api/v1/catalog-entries/Quest/1879048439", "GET /api/v1/catalog-entries/{id}/{id}")]
    [InlineData("GET", TranslationSystemBaseUrl + "api/v1/catalog-entries/typed%20by%20a%20reader/7", "GET /api/v1/catalog-entries/{id}/{id}")]
    [InlineData("GET", TranslationSystemBaseUrl + "api/v1/catalog-entries/Quest/-7", "GET /api/v1/catalog-entries/{id}/{id}")]
    [InlineData("GET", TranslationSystemBaseUrl + "api/v1/catalog-entries?page=2", "GET /api/v1/catalog-entries")]
    [InlineData("GET", TranslationSystemBaseUrl + "api/v1/translation-files/pl", "GET /api/v1/translation-files/pl")]
    [InlineData("GET", TranslationSystemBaseUrl, "GET /")]
    [InlineData("GET", ListHref, "GET /api/v1/translations")]
    [InlineData("GET", ListHref + "?search=axe&status=Draft&page=3&pageSize=50", "GET /api/v1/translations")]
    [InlineData("GET", ListHref + "?search=x%26after%3Dabc&page=1&pageSize=50", "GET /api/v1/translations")]
    [InlineData("GET", ListHref + "?after=0,620756992,1002&page=1&pageSize=50", "GET /api/v1/translations?After")]
    [InlineData("GET", ListHref + "?search=axe&after=0,620756992,1003&page=2&pageSize=25", "GET /api/v1/translations?After")]
    public void EndpointOf_ForARequest_NamesTheEndpointWithoutIdsOrQueryValues(string method, string address, string expected)
    {
        using HttpRequestMessage request = new(new HttpMethod(method), address);

        string endpoint = HttpClientsDependencyInjectionExtensions.EndpointOf(request);

        endpoint.ShouldBe(expected);
    }

    private static ServiceProvider BuildProvider(HttpMessageHandler transport)
    {
        ServiceCollection services = new();
        services.AddLogging();
        services.AddSingleton<IOptions<AuthSystemSettings>>(Microsoft.Extensions.Options.Options.Create(new AuthSystemSettings
        {
            BaseUrl = AuthBaseUrl,
            Authority = "https://auth.lotro.test",
            ClientId = "lotrokoniecdev-web",
            CallbackPath = "/callback",
            SignedOutCallbackPath = "/signout-callback-oidc",
            Scopes = ["openid"]
        }));
        services.AddSingleton<IOptions<TranslationSystemSettings>>(Microsoft.Extensions.Options.Options.Create(
            new TranslationSystemSettings { BaseUrl = TranslationSystemBaseUrl }));
        services.AddHttpClients();
        services.AddHttpClient<IAuthSystemClient, AuthSystemClient>()
            .ConfigurePrimaryHttpMessageHandler(() => transport);
        services.AddHttpClient<ITranslationSystemClient, TranslationSystemClient>()
            .ConfigurePrimaryHttpMessageHandler(() => transport);

        return services.BuildServiceProvider();
    }

    /// <summary>Fails on one address, with a 503 unless told otherwise, and answers an empty object on every other.</summary>
    private sealed class FailingAddressHandler : HttpMessageHandler
    {
        private readonly Uri _failingAddress;
        private readonly Func<HttpResponseMessage> _fail;
        private int _failureCount;

        public int FailureCount => _failureCount;

        public FailingAddressHandler(string failingAddress, Func<HttpResponseMessage>? fail = null)
        {
            _failingAddress = new Uri(failingAddress);
            _fail = fail ?? (() => new HttpResponseMessage(HttpStatusCode.ServiceUnavailable));
        }

        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri == _failingAddress)
            {
                Interlocked.Increment(ref _failureCount);
                return Task.FromResult(_fail());
            }

            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent("{}", System.Text.Encoding.UTF8, "application/json")
            });
        }
    }
}

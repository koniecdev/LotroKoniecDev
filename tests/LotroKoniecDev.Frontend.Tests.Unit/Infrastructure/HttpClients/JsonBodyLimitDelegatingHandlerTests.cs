using System.Net;
using LotroKoniecDev.Frontend.Infrastructure.Errors;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients.AuthSystemHttpClients;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients.TranslationSystemHttpClients;
using LotroKoniecDev.Frontend.Settings;
using LotroKoniecDev.Frontend.Tests.Unit.Shared;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.HttpClients;

/// <summary>
/// A JSON body over an API's limit never leaves the website. The tests go through the real
/// <c>AddHttpClients</c> registration, because each client has the limit of its own API.
/// </summary>
public sealed class JsonBodyLimitDelegatingHandlerTests
{
    private const string TranslationSystemBaseUrl = "https://tms.lotro.test/";
    private const string AuthBaseUrl = "https://auth.lotro.test/";
    private const string SaveHref = TranslationSystemBaseUrl + "api/v1/translations/3f2504e0-4f89-41d3-9a0c-0305e82c3301/translated-text";
    private const string OtherSaveHref = TranslationSystemBaseUrl + "api/v1/translations/3f2504e0-4f89-41d3-9a0c-0305e82c3302/translated-text";
    private const string AccountHref = AuthBaseUrl + "auth/account/change-email";

    private const int Limit = 1024 * 1024;
    private const int BytesAroundTheText = 11; // {"text":""}

    private const int CallsPastTheBreakerThroughput =
        HttpClientsDependencyInjectionExtensions.CircuitBreakerMinimumThroughput + 2;

    [Theory]
    [InlineData(Limit, true)]
    [InlineData(Limit + 1, false)]
    public async Task TranslationSystemClient_ForAJsonBody_SendsItUpToTheLimit(int size, bool isSent)
    {
        // Arrange
        CountingHandler transport = new();
        await using ServiceProvider provider = BuildProvider(transport);
        ITranslationSystemClient client = provider.GetRequiredService<ITranslationSystemClient>();

        // Act
        ApiResult result = await client.PutApiResultAsync(SaveHref, BodyOf(size));

        // Assert
        result.IsSuccess.ShouldBe(isSent);
        transport.BodySizes.ShouldBe(isSent ? [size] : []);
    }

    [Theory]
    [InlineData(Limit, true)]
    [InlineData(Limit + 1, false)]
    public async Task AuthSystemClient_ForAJsonBody_SendsItUpToTheLimit(int size, bool isSent)
    {
        // Arrange
        CountingHandler transport = new();
        await using ServiceProvider provider = BuildProvider(transport);
        IAuthSystemClient client = provider.GetRequiredService<IAuthSystemClient>();

        // Act
        ApiResult result = await client.PostApiResultAsync(AccountHref, BodyOf(size));

        // Assert
        result.IsSuccess.ShouldBe(isSent);
        transport.BodySizes.ShouldBe(isSent ? [size] : []);
    }

    [Fact]
    public async Task TranslationSystemClient_ForPolishLetters_CountsThemAsTheyAreSent()
    {
        // Arrange: a Polish letter takes six bytes in the JSON, so this text is far under the limit in letters.
        CountingHandler transport = new();
        await using ServiceProvider provider = BuildProvider(transport);
        ITranslationSystemClient client = provider.GetRequiredService<ITranslationSystemClient>();

        // Act
        ApiResult result = await client.PutApiResultAsync(SaveHref, new { text = new string('ą', Limit / 6) });

        // Assert
        result.IsFailure.ShouldBeTrue();
        transport.BodySizes.ShouldBeEmpty();
    }

    [Fact]
    public async Task TranslationSystemClient_ForABodyOverTheLimit_SaysThatTheDataIsTooLarge()
    {
        // Arrange
        await using ServiceProvider provider = BuildProvider(new CountingHandler());
        ITranslationSystemClient client = provider.GetRequiredService<ITranslationSystemClient>();

        // Act
        ApiResult result = await client.PutApiResultAsync(SaveHref, BodyOf(Limit + 1));

        // Assert
        result.ProblemDetails.ShouldNotBeNull().Status.ShouldBe(StatusCodes.Status413PayloadTooLarge);
        ApiProblemCopy.Describe(result.ProblemDetails, "Zapis się nie udał.").Message.ShouldBe("Wysyłane dane są za duże.");
    }

    [Fact]
    public async Task TranslationSystemClient_ForABodyOverTheLimit_LogsTheEndpointAndTheSizeWithoutTheText()
    {
        // Arrange
        using CapturingLoggerProvider log = new();
        await using ServiceProvider provider = BuildProvider(new CountingHandler(), log);
        ITranslationSystemClient client = provider.GetRequiredService<ITranslationSystemClient>();

        // Act
        await client.PutApiResultAsync(SaveHref, BodyOf(Limit + 1));

        // Assert
        log.Entries.Where(entry => entry.Level == LogLevel.Information && entry.Message.StartsWith("Refused", StringComparison.Ordinal))
            .ShouldHaveSingleItem().Message.ShouldBe(
                "Refused a body of 1048577 bytes for PUT /api/v1/translations/{id}/translated-text before it was sent: the API reads at most 1048576.");
    }

    [Fact]
    public async Task TranslationSystemClient_AfterManyBodiesOverTheLimit_StillSendsTheSaveOfAnotherRow()
    {
        // Arrange
        CountingHandler transport = new();
        await using ServiceProvider provider = BuildProvider(transport);
        ITranslationSystemClient client = provider.GetRequiredService<ITranslationSystemClient>();
        for (int call = 0; call < CallsPastTheBreakerThroughput; call++)
        {
            await client.PutApiResultAsync(SaveHref, BodyOf(Limit + 1));
        }

        // Act
        ApiResult otherRow = await client.PutApiResultAsync(OtherSaveHref, new { text = "Topór" });

        // Assert
        otherRow.IsSuccess.ShouldBeTrue();
        transport.BodySizes.Count.ShouldBe(1);
    }

    [Fact]
    public async Task TranslationSystemClient_ForAFileOverTheLimit_SendsIt()
    {
        // Arrange
        CountingHandler transport = new();
        await using ServiceProvider provider = BuildProvider(transport);
        ITranslationSystemClient client = provider.GetRequiredService<ITranslationSystemClient>();
        using MultipartFormDataContent export = new() { { new ByteArrayContent(new byte[2 * Limit]), "file", "exported.txt" } };

        // Act
        ApiResult result = await client.SendMultipartApiResultAsync(
            HttpMethod.Post, TranslationSystemBaseUrl + "api/v1/game-versions/3f2504e0-4f89-41d3-9a0c-0305e82c3301/import", export);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        transport.BodySizes.ShouldHaveSingleItem().ShouldBeGreaterThan(2 * Limit);
    }

    private static object BodyOf(int size) => new { text = new string('a', size - BytesAroundTheText) };

    private static ServiceProvider BuildProvider(HttpMessageHandler transport, ILoggerProvider? log = null)
    {
        ServiceCollection services = new();
        services.AddLogging(logging =>
        {
            if (log is not null)
            {
                logging.AddProvider(log);
            }
        });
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

    /// <summary>Notes the size of every body that leaves the website, and answers 200.</summary>
    private sealed class CountingHandler : HttpMessageHandler
    {
        public List<long> BodySizes { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            BodySizes.Add((await request.Content!.ReadAsByteArrayAsync(cancellationToken)).Length);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}

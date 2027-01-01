using System.Text.Json;
using System.Text.Json.Serialization;
using Bogus;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth.Register;
using LotroKoniecDev.SharedKernel.StronglyTypedIds;
using LotroKoniecDev.TranslationSystem.E2E.Tests.Clients;
using LotroKoniecDev.TranslationSystem.E2E.Tests.Clients.Responses;

namespace LotroKoniecDev.TranslationSystem.E2E.Tests;

[Collection("E2E")]
public abstract class E2ETestBase : IAsyncLifetime
{
    protected static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private const string TranslatorPassword = "TranslatorPass123!";

    private readonly List<IDisposable> _disposables = [];

    protected E2ETestFixture Fixture { get; }
    protected AuthApiClient AuthApi { get; }
    protected Faker Faker { get; } = new();

    protected E2ETestBase(E2ETestFixture fixture)
    {
        Fixture = fixture;
        AuthApi = new AuthApiClient(fixture.AuthApiBaseUrl, JsonOptions);
        _disposables.Add(AuthApi);
    }

    /// <summary>
    /// An empty catalog per test, so counts are deterministic. The download is not: until the next rebuild the
    /// running API still serves the file of the test before (#1941), so wait in it for a text no other test uses.
    /// </summary>
    public virtual async Task InitializeAsync() => await Fixture.ResetTranslationDataAsync();

    /// <summary>Anonymous when <paramref name="bearerToken"/> is null; disposed with the test.</summary>
    protected TranslationSystemApiClient CreateTmsClient(string? bearerToken = null)
    {
        TranslationSystemApiClient client = new(Fixture.TmsApiBaseUrl, JsonOptions, bearerToken);
        _disposables.Add(client);
        return client;
    }

    protected async Task<string> LoginAsAdminAsync()
    {
        TokenResponse token = await AuthApi.LoginAsync(E2ETestFixture.AdminEmail, E2ETestFixture.AdminPassword);
        return token.AccessToken;
    }

    /// <summary>
    /// Confirms the e-mail through the database, because no confirmation e-mail can arrive here.
    /// </summary>
    protected async Task<RegisteredTranslator> RegisterAndLoginTranslatorAsync()
    {
        string username = $"translator{Faker.Random.AlphaNumeric(10)}";
        string email = $"{username}@lotro-translator.pl";

        RegisterRequest request = new(
            username,
            email,
            TranslatorPassword,
            AcceptedPrivacyPolicy: true,
            AcceptedTermsOfService: true);

        await AuthApi.RegisterAsync(request);
        IdentityId identityId = await Fixture.ConfirmUserEmailAsync(email);
        TokenResponse token = await AuthApi.LoginAsync(email, TranslatorPassword);
        return new RegisteredTranslator(identityId, username, email, token.AccessToken);
    }

    public virtual Task DisposeAsync()
    {
        foreach (IDisposable disposable in _disposables)
        {
            disposable.Dispose();
        }

        return Task.CompletedTask;
    }

    protected sealed record RegisteredTranslator(IdentityId IdentityId, string Username, string Email, string AccessToken);
}

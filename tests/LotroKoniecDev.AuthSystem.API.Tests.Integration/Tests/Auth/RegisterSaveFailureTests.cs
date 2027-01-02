using System.Data.Common;
using Npgsql;
using LotroKoniecDev.AuthSystem.API.Outbox;
using LotroKoniecDev.AuthSystem.API.Services.RateLimiting;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Bases;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Factories;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth.Register;
using LotroKoniecDev.AuthSystem.Persistence;
using LotroKoniecDev.AuthSystem.Persistence.DbContexts;
using LotroKoniecDev.AuthSystem.Persistence.Outbox;

namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Tests.Auth;

/// <summary>
/// The sign-up form writes one row, the same for every address (ADR-0093), so a failed write answers the same
/// for every address too.
/// </summary>
public sealed class RegisterSaveFailureTests : EndpointsTestBase
{
    private static readonly Uri RegisterEndpoint = new("auth/register", UriKind.Relative);

    /// <summary>
    /// The replay writes one row and spends one permit, so the inbox still has the rest of its budget.
    /// </summary>
    [Fact]
    public async Task Register_ShouldQueueOneMessageAndSpendOnePermit_WhenATransientFailureHitsTheWrite()
    {
        // Arrange
        RegisterRequest request = NewRequest();
        Factory.DbCommandFailures.FailNext(IsOutboxInsert, CreateTransientFailure);

        // Act
        using HttpResponseMessage response = await ApiClient.Http.PostAsJsonAsync(RegisterEndpoint, request);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        Factory.DbCommandFailures.FailuresInjected.ShouldBe(1);
        (await OutboxAssertions.CountOutboxRowsAsync(Factory, nameof(RegistrationRequested))).ShouldBe(1);

        for (int permit = 1; permit < AccountBudgets.RegistrationPermitLimit; permit++)
        {
            using HttpResponseMessage next = await ApiClient.Http.PostAsJsonAsync(RegisterEndpoint, request);
            next.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        }
    }

    /// <summary>
    /// The commit landed and only its answer was lost. The person gets the usual answer, one permit is spent,
    /// and the replay's second row only brings a second good link.
    /// </summary>
    [Fact]
    public async Task Register_ShouldAcceptAndSpendOnePermit_WhenTheAnswerOfTheCommitIsLost()
    {
        // Arrange
        RegisterRequest request = NewRequest();
        Factory.DbCommitFailures.FailNextCommitAfterItLands(
            eventData => eventData.Context is AuthDbContext db
                         && db.ChangeTracker.Entries<OutboxMessage>()
                             .Any(entry => entry.Entity.Type == nameof(RegistrationRequested)),
            CreateTransientFailure);

        // Act
        using HttpResponseMessage response = await ApiClient.Http.PostAsJsonAsync(RegisterEndpoint, request);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        Factory.DbCommitFailures.FailuresInjected.ShouldBe(1);
        (await OutboxAssertions.CountOutboxRowsAsync(Factory, nameof(RegistrationRequested))).ShouldBe(2);

        for (int permit = 1; permit < AccountBudgets.RegistrationPermitLimit; permit++)
        {
            using HttpResponseMessage next = await ApiClient.Http.PostAsJsonAsync(RegisterEndpoint, request);
            next.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        }
    }

    /// <summary>
    /// The form is the only way for a new person to get a mail, so an outage must not use up their tries.
    /// </summary>
    [Fact]
    public async Task Register_ShouldSpendNoPermit_WhenTheDatabaseIsDown()
    {
        // Arrange
        RegisterRequest request = NewRequest();
        Factory.DbCommandFailures.FailEvery(IsOutboxInsert, CreatePermanentFailure);
        for (int attempt = 0; attempt < AccountBudgets.RegistrationPermitLimit; attempt++)
        {
            using HttpResponseMessage failed = await ApiClient.Http.PostAsJsonAsync(RegisterEndpoint, request);
            failed.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        }

        Factory.DbCommandFailures.Disarm();

        // Act
        using HttpResponseMessage response = await ApiClient.Http.PostAsJsonAsync(RegisterEndpoint, request);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Register_ShouldReturnInternalServerError_WhenTheWriteFails_WhateverTheAddressIs(bool taken)
    {
        // Arrange
        string email = taken
            ? (await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker)).Account.Email
            : UserFactory.GenerateUniqueEmail(Faker);
        Factory.DbCommandFailures.FailNext(IsOutboxInsert, CreatePermanentFailure);

        // Act
        using HttpResponseMessage response = await ApiClient.Http.PostAsJsonAsync(RegisterEndpoint, NewRequest(email));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        Factory.DbCommandFailures.FailuresInjected.ShouldBe(1);
        (await OutboxAssertions.CountOutboxRowsAsync(Factory, nameof(RegistrationRequested))).ShouldBe(0);
    }

    /// <summary>
    /// The Polish error page is for a browser only (#867). The frontend's back-channel sends the first
    /// value, and curl or fetch send <c>*/*</c>. Each of them keeps the problem details it can parse.
    /// </summary>
    [Theory]
    [InlineData("application/vnd.dev-lotrokoniecdev.hateoas.json")]
    [InlineData("application/json")]
    [InlineData("*/*")]
    [InlineData(null)]
    public async Task Register_ShouldAnswerAnApiClientWithProblemDetails_WhenTheWriteFails(string? accept)
    {
        // Arrange
        Factory.DbCommandFailures.FailNext(IsOutboxInsert, CreatePermanentFailure);

        using HttpRequestMessage request = new(HttpMethod.Post, RegisterEndpoint);
        request.Content = JsonContent.Create(NewRequest());
        if (accept is not null)
        {
            request.Headers.Accept.ParseAdd(accept);
        }

        // Act
        using HttpResponseMessage response = await ApiClient.Http.SendAsync(request);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
        response.Content.Headers.ContentType.ShouldNotBeNull().MediaType.ShouldBe("application/problem+json");
        using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        json.RootElement.GetProperty("errorCode").GetString().ShouldBe("Internal.UnhandledException");
    }

    public RegisterSaveFailureTests(AuthSystemApiFactory appFactory) : base(appFactory) { }

    private RegisterRequest NewRequest(string? email = null) => new(
        email ?? UserFactory.GenerateUniqueEmail(Faker),
        AcceptedPrivacyPolicy: true,
        AcceptedTermsOfService: true);

    private static bool IsOutboxInsert(DbCommand command) =>
        command.CommandText.Contains($"INSERT INTO {DatabaseSchemas.Auth}.\"OutboxMessages\"", StringComparison.Ordinal);

    private static NpgsqlException CreateTransientFailure() =>
        new("The operation has timed out", new TimeoutException());

    private static PostgresException CreatePermanentFailure() =>
        new("simulated permanent failure", "ERROR", "ERROR", PostgresErrorCodes.NotNullViolation);
}

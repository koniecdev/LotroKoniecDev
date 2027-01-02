using System.Data.Common;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using LotroKoniecDev.AuthSystem.API.BackgroundServices;
using LotroKoniecDev.AuthSystem.API.Outbox;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Bases;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Factories;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth.Register;
using LotroKoniecDev.AuthSystem.Persistence;
using LotroKoniecDev.AuthSystem.Persistence.DbContexts;
using LotroKoniecDev.AuthSystem.Persistence.Outbox;

namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Tests.Auth;

/// <summary>
/// The sign-up form's API twin (ADR-0093). It queues one message for every address, so the answer, and the
/// commands behind it, are the same whatever the address is.
/// </summary>
public sealed class RegisterEndpointTests : EndpointsTestBase
{
    private static readonly Uri RegisterEndpoint = new("auth/register", UriKind.Relative);

    public RegisterEndpointTests(AuthSystemApiFactory appFactory) : base(appFactory) { }

    [Fact]
    public async Task Register_ShouldAcceptAndMailTheLinkButCreateNoAccount_WhenTheAddressIsFree()
    {
        // Arrange
        RegisterRequest request = NewRequest();

        // Act
        using HttpResponseMessage response = await ApiClient.Http.PostAsJsonAsync(RegisterEndpoint, request);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        (await response.Content.ReadAsStringAsync()).ShouldBeEmpty();

        await AccountConfirmationEmailSpy.WaitForRegistrationLinkAsync(request.Email);
        AccountConfirmationEmailSpy.RegistrationLinkEmailsTo(request.Email).ShouldHaveSingleItem();
        AccountConfirmationEmailSpy.RegistrationAttemptedNoticeCountTo(request.Email).ShouldBe(0);
        (await AccountExistsOnAsync(request.Email)).ShouldBeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Register_ShouldAnswerAsForAFreeAddressAndNotifyTheOwner_WhenTheAddressHasAnAccount(
        bool inOtherLetterCase)
    {
        // Arrange
        (TestAccount existing, _) = await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker);
        string typedEmail = inOtherLetterCase ? existing.Email.ToUpperInvariant() : existing.Email;

        // Act
        using HttpResponseMessage takenResponse =
            await ApiClient.Http.PostAsJsonAsync(RegisterEndpoint, NewRequest(typedEmail));
        using HttpResponseMessage freeResponse =
            await ApiClient.Http.PostAsJsonAsync(RegisterEndpoint, NewRequest());

        // Assert
        takenResponse.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        takenResponse.StatusCode.ShouldBe(freeResponse.StatusCode);
        (await takenResponse.Content.ReadAsStringAsync()).ShouldBe(await freeResponse.Content.ReadAsStringAsync());
        takenResponse.Content.Headers.ContentType.ShouldBe(freeResponse.Content.Headers.ContentType);

        await AccountConfirmationEmailSpy.WaitForRegistrationAttemptedCaptureAsync(existing.Email);
        AccountConfirmationEmailSpy.RegistrationAttemptedNoticeCountTo(existing.Email).ShouldBe(1);
        AccountConfirmationEmailSpy.RegistrationLinkEmailsTo(typedEmail).ShouldBeEmpty();
    }

    /// <summary>
    /// A reserved address (#684) has no account to tell, so it gets no mail, and the caller cannot see that.
    /// </summary>
    [Fact]
    public async Task Register_ShouldAnswerAsForAFreeAddressAndMailNobody_WhenTheAddressIsReserved()
    {
        // Arrange
        string reservedEmail = await ReserveAnAddressAsync();

        // Act
        using HttpResponseMessage response =
            await ApiClient.Http.PostAsJsonAsync(RegisterEndpoint, NewRequest(reservedEmail));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        (await response.Content.ReadAsStringAsync()).ShouldBeEmpty();

        OutboxMessage? sent = await OutboxAssertions.WaitForOutboxRowAsync(
            Factory, row => row.Type == nameof(RegistrationRequested) && row.IsProcessed());
        sent.ShouldNotBeNull();
        (await OutboxAssertions.WaitForInboxRowsAsync(Factory, sent.Id)).ShouldBe(1);
        AccountConfirmationEmailSpy.RegistrationLinkEmailsTo(reservedEmail).ShouldBeEmpty();
        AccountConfirmationEmailSpy.RegistrationAttemptedNoticeCountTo(reservedEmail).ShouldBe(0);
    }

    /// <summary>
    /// The heart of ADR-0093: what the request never reads, no answer and no time can give away. No relay on
    /// this host, because the mail worker does read the accounts.
    /// </summary>
    [Theory]
    [InlineData(AddressState.Free)]
    [InlineData(AddressState.Taken)]
    [InlineData(AddressState.Reserved)]
    public async Task Register_ShouldNeverTouchTheAccountsAndQueueOneMessage_WhateverTheAddressIs(AddressState state)
    {
        // Arrange
        string email = state switch
        {
            AddressState.Free => UserFactory.GenerateUniqueEmail(Faker),
            AddressState.Taken => (await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker)).Account.Email,
            AddressState.Reserved => await ReserveAnAddressAsync(),
            _ => throw new ArgumentOutOfRangeException(nameof(state), state, null)
        };

        CommandRecorder recorder = new();
        await using WebApplicationFactory<Program> host = Factory.WithWebHostBuilder(builder =>
            builder.ConfigureTestServices(services =>
            {
                AuthSystemApiFactory.RemoveHostedService<OutboxRelay>(services);
                services.ConfigureDbContext<AuthDbContext>(options => options.AddInterceptors(recorder));
            }));
        using HttpClient client = host.CreateClient();
        recorder.Clear();

        // Act
        using HttpResponseMessage response = await client.PostAsJsonAsync(RegisterEndpoint, NewRequest(email));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        string command = recorder.Commands.ShouldHaveSingleItem();
        command.ShouldContain($"INSERT INTO {DatabaseSchemas.Auth}.\"OutboxMessages\"");
        (await OutboxAssertions.CountOutboxRowsAsync(Factory, nameof(RegistrationRequested))).ShouldBe(1);
    }

    /// <summary>
    /// Sent rows stay for ever (ADR-0037 §6) and an erasure finds them by an account id, which this message
    /// does not have.
    /// </summary>
    [Theory]
    [InlineData(AddressState.Free)]
    [InlineData(AddressState.Taken)]
    [InlineData(AddressState.Reserved)]
    public async Task Register_ShouldLeaveNoTypedAddressInTheOutbox_OnceTheMessageIsSent(AddressState state)
    {
        // Arrange
        string email = state switch
        {
            AddressState.Free => UserFactory.GenerateUniqueEmail(Faker),
            AddressState.Taken => (await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker)).Account.Email,
            AddressState.Reserved => await ReserveAnAddressAsync(),
            _ => throw new ArgumentOutOfRangeException(nameof(state), state, null)
        };

        // Act
        using HttpResponseMessage response = await ApiClient.Http.PostAsJsonAsync(RegisterEndpoint, NewRequest(email));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        OutboxMessage? sent = await OutboxAssertions.WaitForOutboxRowAsync(
            Factory, row => row.Type == nameof(RegistrationRequested) && row.IsProcessed());
        sent.ShouldNotBeNull();
        sent.Payload.ShouldBe("{}");
    }

    /// <summary>
    /// A page opened before the deploy of #1151 still posts a username and a password. Both are ignored: the
    /// person gets the new mail, and a bad password refuses nothing.
    /// </summary>
    [Fact]
    public async Task Register_ShouldIgnoreAUsernameAndAPassword_WhenAnOlderFormStillSendsThem()
    {
        // Arrange
        RegisterRequest request = NewRequest();
        JsonObject body = JsonSerializer.SerializeToNode(request, ApiClient.JsonOptions)!.AsObject();
        body["username"] = "kasia 92";
        body["password"] = "weak";

        // Act
        using HttpResponseMessage response = await ApiClient.Http.PostAsJsonAsync(RegisterEndpoint, body);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Accepted);
        await AccountConfirmationEmailSpy.WaitForRegistrationLinkAsync(request.Email);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not-an-address")]
    [InlineData("kasia@example.com\n")]
    public async Task Register_ShouldReturnBadRequestAndQueueNothing_WhenTheAddressIsNotValid(string email)
    {
        // Act
        using HttpResponseMessage response = await ApiClient.Http.PostAsJsonAsync(RegisterEndpoint, NewRequest(email));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        json.RootElement.GetProperty("errorCode").GetString().ShouldBe("RequestRegistration.Validation");
        (await OutboxAssertions.CountOutboxRowsAsync(Factory, nameof(RegistrationRequested))).ShouldBe(0);
    }

    [Fact]
    public async Task Register_ShouldReturnBadRequestAndQueueNothing_WhenTheBodyHasNoAddress()
    {
        // Act
        using HttpResponseMessage response = await ApiClient.Http.PostAsJsonAsync(
            RegisterEndpoint, new { acceptedPrivacyPolicy = true, acceptedTermsOfService = true });

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        json.RootElement.GetProperty("errorCode").GetString().ShouldBe("RequestRegistration.Validation");
        (await OutboxAssertions.CountOutboxRowsAsync(Factory, nameof(RegistrationRequested))).ShouldBe(0);
    }

    [Theory]
    [InlineData(250, HttpStatusCode.Accepted, 1)]
    [InlineData(251, HttpStatusCode.BadRequest, 0)]
    public async Task Register_ShouldRefuseTheAddress_OnlyWhenItIsOverTheLengthLimit(
        int length,
        HttpStatusCode expectedStatusCode,
        int expectedMessages)
    {
        // Arrange
        string email = UserFactory.GenerateUniqueEmail(Faker).PadLeft(length, 'a');

        // Act
        using HttpResponseMessage response = await ApiClient.Http.PostAsJsonAsync(RegisterEndpoint, NewRequest(email));

        // Assert
        response.StatusCode.ShouldBe(expectedStatusCode);
        (await OutboxAssertions.CountOutboxRowsAsync(Factory, nameof(RegistrationRequested))).ShouldBe(expectedMessages);
    }

    [Theory]
    [InlineData(false, true, "You must accept the privacy policy to register.")]
    [InlineData(true, false, "You must accept the terms of service to register.")]
    public async Task Register_ShouldReturnBadRequestAndQueueNothing_WhenADocumentIsNotAccepted(
        bool acceptedPrivacyPolicy,
        bool acceptedTermsOfService,
        string expectedMessage)
    {
        // Arrange
        RegisterRequest request = NewRequest() with
        {
            AcceptedPrivacyPolicy = acceptedPrivacyPolicy,
            AcceptedTermsOfService = acceptedTermsOfService
        };

        // Act
        using HttpResponseMessage response = await ApiClient.Http.PostAsJsonAsync(RegisterEndpoint, request);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await response.Content.ReadAsStringAsync()).ShouldContain(expectedMessage);
        (await OutboxAssertions.CountOutboxRowsAsync(Factory, nameof(RegistrationRequested))).ShouldBe(0);
    }

    public enum AddressState
    {
        Free,
        Taken,
        Reserved
    }

    private RegisterRequest NewRequest(string? email = null) => new(
        email ?? UserFactory.GenerateUniqueEmail(Faker),
        AcceptedPrivacyPolicy: true,
        AcceptedTermsOfService: true);

    private async Task<string> ReserveAnAddressAsync()
    {
        (TestAccount holder, _) = await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker);
        string reservedEmail = UserFactory.GenerateUniqueEmail(Faker);
        await AccountStateFactory.ReserveAddressAsync(Factory.Services, holder.Email, reservedEmail);
        return reservedEmail;
    }

    private async Task<bool> AccountExistsOnAsync(string email)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        AuthDbContext db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        return await db.Users.AsNoTracking().AnyAsync(user => user.NormalizedEmail == email.ToUpperInvariant());
    }

    /// <summary>
    /// Every command EF Core runs as a reader, which covers each query and each save of this app.
    /// </summary>
    private sealed class CommandRecorder : DbCommandInterceptor
    {
        private readonly Lock _lock = new();
        private readonly List<string> _commands = [];

        public IReadOnlyList<string> Commands
        {
            get
            {
                lock (_lock)
                {
                    return [.. _commands];
                }
            }
        }

        public void Clear()
        {
            lock (_lock)
            {
                _commands.Clear();
            }
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            Record(command);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            Record(command);
            return base.NonQueryExecutingAsync(command, eventData, result, cancellationToken);
        }

        private void Record(DbCommand command)
        {
            lock (_lock)
            {
                _commands.Add(command.CommandText);
            }
        }
    }
}

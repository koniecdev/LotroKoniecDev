using System.Net.Http.Headers;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.DependencyInjection;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Bases;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Factories;
using LotroKoniecDev.AuthSystem.Contracts.Features.SecurityEvents;
using LotroKoniecDev.AuthSystem.Contracts.Hateoas;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth.Register;
using LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationUsers.Entities;
using LotroKoniecDev.AuthSystem.Persistence.DbContexts;
using LotroKoniecDev.AuthSystem.Persistence.SecurityEvents;
using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.SharedKernel.Authorization;
using LotroKoniecDev.SharedKernel.StronglyTypedIds;

namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Tests.SecurityEvents;

/// <summary>
/// The admin's read-only view of an account's trail (spec 0015). The account is found by its exact
/// current e-mail, then its exact username.
/// </summary>
public sealed class SearchSecurityEventsEndpointTests : EndpointsTestBase
{
    private const string Password = "TestPass1!";
    private const string SearchPath = "auth/admin/security-events/search";

    public SearchSecurityEventsEndpointTests(AuthSystemApiFactory appFactory) : base(appFactory)
    {
    }

    [Fact]
    public async Task Search_WithoutAToken_ShouldAnswer401()
    {
        using HttpResponseMessage response = await ApiClient.Http.PostAsJsonAsync(
            new Uri(SearchPath, UriKind.Relative), new SearchSecurityEventsRequest("anyone"));

        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Search_AsATranslator_ShouldAnswer403()
    {
        // Arrange
        (RegisterRequest translator, _) =
            await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker, AccountConfirmationEmailSpy, Password);
        string token = await GetAccessTokenAsync(translator.Email, Password);

        // Act
        using HttpResponseMessage response = await SearchAsync(token, new SearchSecurityEventsRequest(translator.Email));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Search_AsAnAdmin_ShouldFindTheAccountByEmailOrUsername_NewestFirst(bool byEmail)
    {
        // Arrange
        string adminToken = await GetAdminTokenAsync();
        (RegisterRequest subject, IdentityId subjectId) =
            await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker, AccountConfirmationEmailSpy, Password);

        // Act
        using HttpResponseMessage response = await SearchAsync(
            adminToken, new SearchSecurityEventsRequest(byEmail ? subject.Email.ToUpperInvariant() : subject.Username));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        SecurityEventsResponse page = (await response.Content.ReadFromJsonAsync<SecurityEventsResponse>()).ShouldNotBeNull();
        page.AccountId.ShouldBe(subjectId.Value);
        page.UserName.ShouldBe(subject.Username);
        page.Events.Select(e => e.Kind).ShouldBe([SecurityEventNames.Kinds.EmailConfirmed, SecurityEventNames.Kinds.AccountCreated]);
        page.HasOlder.ShouldBeFalse();
    }

    [Fact]
    public async Task Search_ForAUsernameWithAnAtSign_ShouldFindItAfterTheEmailLookupMisses()
    {
        // Arrange: a name from before #334 may hold an '@' (ADR-0022).
        string adminToken = await GetAdminTokenAsync();
        string oldStyleName = "kasia@" + Faker.Random.AlphaNumeric(6);
        await using (AsyncServiceScope scope = Factory.Services.CreateAsyncScope())
        {
            AuthDbContext db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
            ApplicationUser user = new()
            {
                Id = Guid.CreateVersion7(),
                UserName = oldStyleName,
                NormalizedUserName = oldStyleName.ToUpperInvariant(),
                Email = UserFactory.GenerateUniqueEmail(Faker),
                SecurityStamp = Guid.NewGuid().ToString()
            };
            user.NormalizedEmail = user.Email!.ToUpperInvariant();
            db.Users.Add(user);
            SecurityEventStamp.Add(db, user.Id, SecurityEventKind.AccountCreated);
            await db.SaveChangesAsync();
        }

        // Act
        using HttpResponseMessage response = await SearchAsync(adminToken, new SearchSecurityEventsRequest(oldStyleName));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<SecurityEventsResponse>()).ShouldNotBeNull().UserName.ShouldBe(oldStyleName);
    }

    [Fact]
    public async Task Search_ForAnUnknownAccount_ShouldAnswer404()
    {
        string adminToken = await GetAdminTokenAsync();

        using HttpResponseMessage response = await SearchAsync(
            adminToken, new SearchSecurityEventsRequest(UserFactory.GenerateUniqueEmail(Faker)));

        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("kasia\u0000x")]
    [InlineData("kasia\u0007x")]
    public async Task Search_WithAnAccountNoAccountCanHave_ShouldAnswer400(string escapedAccount)
    {
        string adminToken = await GetAdminTokenAsync();

        using HttpResponseMessage response = await SearchAsync(
            adminToken, new SearchSecurityEventsRequest(System.Text.RegularExpressions.Regex.Unescape(escapedAccount)));

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Theory]
    [InlineData(256, HttpStatusCode.NotFound)]
    [InlineData(257, HttpStatusCode.BadRequest)]
    public async Task Search_AtTheLengthLimit_ShouldLookUpAndPastItShouldAnswer400(int length, HttpStatusCode expected)
    {
        string adminToken = await GetAdminTokenAsync();

        using HttpResponseMessage response = await SearchAsync(
            adminToken, new SearchSecurityEventsRequest(new string('a', length)));

        response.StatusCode.ShouldBe(expected);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Search_WithHalfACursor_ShouldAnswer400(bool onlyTheTime)
    {
        string adminToken = await GetAdminTokenAsync();
        SearchSecurityEventsRequest request = onlyTheTime
            ? new SearchSecurityEventsRequest("anyone", OlderThanOccurredAt: DateTimeOffset.UtcNow)
            : new SearchSecurityEventsRequest("anyone", OlderThanId: Guid.NewGuid());

        using HttpResponseMessage response = await SearchAsync(adminToken, request);

        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Search_PastOnePage_ShouldOfferTheOlderEventsThroughTheCursor()
    {
        // Arrange: one more sign-in than a page holds, with distinct times.
        string adminToken = await GetAdminTokenAsync();
        (RegisterRequest subject, IdentityId subjectId) =
            await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker, AccountConfirmationEmailSpy, Password);
        await AddSignInsAsync(subjectId.Value, 101);

        // Act
        using HttpResponseMessage firstResponse = await SearchAsync(adminToken, new SearchSecurityEventsRequest(subject.Email));
        SecurityEventsResponse first = (await firstResponse.Content.ReadFromJsonAsync<SecurityEventsResponse>()).ShouldNotBeNull();
        SecurityEventResponse last = first.Events[^1];
        using HttpResponseMessage olderResponse = await SearchAsync(
            adminToken, new SearchSecurityEventsRequest(subject.Email, last.OccurredAt, last.Id));
        SecurityEventsResponse older = (await olderResponse.Content.ReadFromJsonAsync<SecurityEventsResponse>()).ShouldNotBeNull();

        // Assert: 103 events in all, none twice, none skipped.
        first.Events.Count.ShouldBe(100);
        first.HasOlder.ShouldBeTrue();
        older.Events.Count.ShouldBe(3);
        older.HasOlder.ShouldBeFalse();
        first.Events.Concat(older.Events).Select(e => e.Id).Distinct().Count().ShouldBe(103);
        first.Events.Concat(older.Events).Select(e => e.OccurredAt).ShouldBeInOrder(SortDirection.Descending);
    }

    [Fact]
    public async Task Search_HidingSignIns_ShouldLeaveOutSignInsRefusalsAndLockouts()
    {
        // Arrange
        string adminToken = await GetAdminTokenAsync();
        (RegisterRequest subject, IdentityId subjectId) =
            await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker, AccountConfirmationEmailSpy, Password);
        await AddSignInsAsync(subjectId.Value, 3);

        // Act
        using HttpResponseMessage response = await SearchAsync(
            adminToken, new SearchSecurityEventsRequest(subject.Email, HideSignIns: true));

        // Assert
        SecurityEventsResponse page = (await response.Content.ReadFromJsonAsync<SecurityEventsResponse>()).ShouldNotBeNull();
        page.Events.Select(e => e.Kind).ShouldBe([SecurityEventNames.Kinds.EmailConfirmed, SecurityEventNames.Kinds.AccountCreated]);
    }

    [Fact]
    public async Task Discovery_ShouldOfferTheRelOnlyToAnAdmin()
    {
        // Arrange
        string adminToken = await GetAdminTokenAsync();
        (RegisterRequest translator, _) =
            await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker, AccountConfirmationEmailSpy, Password);
        string translatorToken = await GetAccessTokenAsync(translator.Email, Password);

        // Act
        IReadOnlyCollection<string> adminRels = await ReadDiscoveryRelsAsync(adminToken);
        IReadOnlyCollection<string> translatorRels = await ReadDiscoveryRelsAsync(translatorToken);

        // Assert
        adminRels.ShouldContain(Rels.SecurityEvents);
        translatorRels.ShouldNotContain(Rels.SecurityEvents);
    }

    private async Task<string> GetAdminTokenAsync()
    {
        (RegisterRequest admin, IdentityId adminId) =
            await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker, AccountConfirmationEmailSpy, Password);
        await using (AsyncServiceScope scope = Factory.Services.CreateAsyncScope())
        {
            UserManager<ApplicationUser> userManager = scope.ServiceProvider.GetRequiredService<UserManager<ApplicationUser>>();
            ApplicationUser user = (await userManager.FindByIdAsync(adminId.Value.ToString())).ShouldNotBeNull();
            (await userManager.AddToRoleAsync(user, AuthConstants.Roles.Admin)).Succeeded.ShouldBeTrue();
        }

        return await GetAccessTokenAsync(admin.Email, Password);
    }

    private async Task AddSignInsAsync(Guid userId, int count)
    {
        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        AuthDbContext db = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        DateTimeOffset start = DateTimeOffset.UtcNow.AddMinutes(1);
        for (int i = 0; i < count; i++)
        {
            db.SecurityEvents.Add(SecurityEvent.Create(
                userId, SecurityEventKind.SignInSucceeded, SecurityEventActor.PasswordHolder,
                start.AddSeconds(i), null, null, null, null, null));
        }

        await db.SaveChangesAsync();
    }

    private async Task<HttpResponseMessage> SearchAsync(string accessToken, SearchSecurityEventsRequest body)
    {
        using HttpRequestMessage request = new(HttpMethod.Post, SearchPath) { Content = JsonContent.Create(body) };
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        return await ApiClient.Http.SendAsync(request);
    }

    private async Task<IReadOnlyCollection<string>> ReadDiscoveryRelsAsync(string accessToken)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, "/");
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        request.Headers.Accept.ParseAdd(MediaTypes.HateoasJson);
        using HttpResponseMessage response = await ApiClient.Http.SendAsync(request);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        using JsonDocument json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return [.. json.RootElement.GetProperty("links").EnumerateArray().Select(link => link.GetProperty("rel").GetString()!)];
    }
}

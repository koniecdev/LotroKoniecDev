using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Bases;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared.Factories;
using LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared;
using LotroKoniecDev.AuthSystem.Contracts.Features.Auth.Register;
using LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationUsers.Entities;
using LotroKoniecDev.AuthSystem.Persistence.DbContexts;
using LotroKoniecDev.AuthSystem.Persistence.SecurityEvents;

namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Tests.Auth;

public sealed class UniqueEmailIndexTests : EndpointsTestBase
{
    public UniqueEmailIndexTests(AuthSystemApiFactory appFactory) : base(appFactory) { }

    [Fact]
    public async Task Users_ShouldRejectCaseVariantDuplicateEmail_AtTheDatabaseLevel()
    {
        // Arrange: first account through the normal path
        (RegisterRequest request, _) =
            await UserFactory.RegisterRandomUserWithRequestAsync(ApiClient, Faker, AccountConfirmationEmailSpy);

        string caseVariantEmail = request.Email.ToUpperInvariant();
        caseVariantEmail.ShouldNotBe(request.Email); // raw-column uniqueness must not be what trips below

        await using AsyncServiceScope scope = Factory.Services.CreateAsyncScope();
        AuthDbContext dbContext = scope.ServiceProvider.GetRequiredService<AuthDbContext>();

        // A direct insert skips every app check, the race RegisterUser describes. Only the unique index on
        // NormalizedEmail keeps this pair from locking both accounts out of login (ADR-0022).
        string username = "dup" + Faker.Random.AlphaNumeric(12);
        ApplicationUser duplicate = new()
        {
            Id = Guid.CreateVersion7(),
            UserName = username,
            NormalizedUserName = username.ToUpperInvariant(),
            Email = caseVariantEmail,
            NormalizedEmail = request.Email.ToUpperInvariant(),
            SecurityStamp = Guid.NewGuid().ToString()
        };
        dbContext.Users.Add(duplicate);
        SecurityEventStamp.Add(dbContext, duplicate.Id, SecurityEventKind.AccountCreated);

        // Act + Assert
        await Should.ThrowAsync<DbUpdateException>(async () => await dbContext.SaveChangesAsync());
    }
}

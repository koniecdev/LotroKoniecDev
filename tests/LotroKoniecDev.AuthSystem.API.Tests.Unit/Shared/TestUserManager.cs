using LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationUsers.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging.Abstractions;

namespace LotroKoniecDev.AuthSystem.API.Tests.Unit.Shared;

/// <summary>
/// A real <see cref="UserManager{TUser}"/> over a substituted store. A substituted one has no hasher and no
/// options, and the account flows that hide an address use both.
/// </summary>
internal static class TestUserManager
{
    public static UserManager<ApplicationUser> Create(
        IUserStore<ApplicationUser> store,
        IUserTwoFactorTokenProvider<ApplicationUser> tokenProvider,
        params IPasswordValidator<ApplicationUser>[] passwordValidators)
    {
        UserManager<ApplicationUser> userManager = new(
            store,
            Microsoft.Extensions.Options.Options.Create(new IdentityOptions()),
            new PasswordHasher<ApplicationUser>(),
            [],
            passwordValidators,
            new UpperInvariantLookupNormalizer(),
            new IdentityErrorDescriber(),
            services: null!,
            NullLogger<UserManager<ApplicationUser>>.Instance);
        userManager.RegisterTokenProvider(TokenOptions.DefaultProvider, tokenProvider);

        return userManager;
    }
}

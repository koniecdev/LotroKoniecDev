using LotroKoniecDev.AuthSystem.API.Features.Auth;
using LotroKoniecDev.AuthSystem.API.Pages.Account;
using LotroKoniecDev.AuthSystem.API.Services.Accounts;
using LotroKoniecDev.AuthSystem.API.Tests.Unit.Shared;
using LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationUsers.Entities;
using LotroKoniecDev.AuthSystem.Persistence.DbContexts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace LotroKoniecDev.AuthSystem.API.Tests.Unit.Pages.Account;

/// <summary>
/// The page and its handler each check the link. What changes between the two checks must show the same view
/// as if the page had seen it, never an error about the name or the password.
/// </summary>
public sealed class CompleteRegistrationModelTests : IDisposable
{
    private const string Email = "frodo@shire.me";
    private const string Password = "TestPass1!";

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero));
    private readonly IUserEmailStore<ApplicationUser> _store = Substitute.For<IUserEmailStore<ApplicationUser>>();
    private readonly AuthDbContext _db = new(new DbContextOptionsBuilder<AuthDbContext>().UseNpgsql().Options);
    private readonly RegistrationLinkTokens _tokens;

    [Fact]
    public async Task OnPostAsync_TheLinkDiesAfterThePageCheckedIt_ShowsTheDeadLinkView()
    {
        // Arrange: the account lookup of the page's own check takes until the end of the link
        CompleteRegistrationModel sut = CreateSut();
        _store.FindByEmailAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns(_ =>
        {
            _clock.Advance(RegistrationLinkTokens.Lifetime);
            return (ApplicationUser?)null;
        });

        // Act
        await sut.OnPostAsync(CancellationToken.None);

        // Assert
        sut.LinkStatus.ShouldBe(RegistrationLinkStatus.Invalid);
        sut.ErrorMessage.ShouldBeNull();
    }

    /// <summary>
    /// Two sends of one form at the same moment (#1877).
    /// </summary>
    [Fact]
    public async Task OnPostAsync_TheAddressIsTakenAfterThePageCheckedIt_ShowsThatTheAccountExists()
    {
        // Arrange
        CompleteRegistrationModel sut = CreateSut();
        _store.FindByEmailAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns((ApplicationUser?)null, new ApplicationUser { Email = Email });

        // Act
        await sut.OnPostAsync(CancellationToken.None);

        // Assert
        sut.LinkStatus.ShouldBe(RegistrationLinkStatus.AddressUnavailable);
        sut.ErrorMessage.ShouldBeNull();
    }

    public void Dispose()
    {
        _db.Dispose();
    }

    public CompleteRegistrationModelTests()
    {
        _tokens = new RegistrationLinkTokens(new EphemeralDataProtectionProvider(), _clock);
    }

    private CompleteRegistrationModel CreateSut()
    {
        UserManager<ApplicationUser> userManager = TestUserManager.Create(
            _store, Substitute.For<IUserTwoFactorTokenProvider<ApplicationUser>>());
        RegistrationLinkService linkService = new(
            _tokens, userManager, Substitute.For<IEmailChangeRevertReservation>());
        CompleteRegistration.Handler handler = new(
            linkService,
            userManager,
            _db,
            new CompleteRegistration.CommandValidator(),
            NullLogger<CompleteRegistration.Handler>.Instance);

        return new CompleteRegistrationModel(linkService, handler)
        {
            Token = _tokens.Create(Email, _clock.GetUtcNow()),
            Username = "frodo",
            Password = Password,
            ConfirmPassword = Password
        };
    }
}

using LotroKoniecDev.AuthSystem.API.Features.Auth;
using LotroKoniecDev.AuthSystem.API.Services.Accounts;
using LotroKoniecDev.AuthSystem.API.Tests.Unit.Shared;
using LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationUsers.Entities;
using LotroKoniecDev.AuthSystem.Persistence.DbContexts;
using LotroKoniecDev.SharedKernel.Monads;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace LotroKoniecDev.AuthSystem.API.Tests.Unit.Features.Auth;

/// <summary>
/// What the handler refuses before it writes anything. The page checks the link, the address and the username
/// first, so a test of the page rarely gets these answers; they count when the link dies or the address is
/// taken in between (ADR-0093). The password rules are checked only here.
/// </summary>
public sealed class CompleteRegistrationHandlerTests : IDisposable
{
    private const string Email = "frodo@shire.me";
    private const string Username = "frodo";
    private const string Password = "TestPass1!";

    private readonly FakeTimeProvider _clock = new(new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero));
    private readonly IUserEmailStore<ApplicationUser> _store = Substitute.For<IUserEmailStore<ApplicationUser>>();
    private readonly AuthDbContext _db = new(new DbContextOptionsBuilder<AuthDbContext>().UseNpgsql().Options);
    private readonly RegistrationLinkTokens _tokens;

    public static TheoryData<string, string, string> BrokenRules { get; } = new()
    {
        { string.Empty, Password, "Username is required." },
        { new string('a', 151), Password, "Username must not exceed 150 characters." },
        { "kasia 92", Password, "Username may contain only letters and digits, without spaces." },
        { Username, "weak", "Password must be at least 8 characters long." }
    };

    [Fact]
    public async Task Handle_TheLinkHasExpired_SaysTheLinkIsDead()
    {
        // Arrange
        string token = _tokens.Create(Email, _clock.GetUtcNow());
        _clock.Advance(RegistrationLinkTokens.Lifetime);

        // Act
        Result result = await CreateSut().Handle(
            new CompleteRegistration.Command(token, Username, Password), CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Auth.InvalidRegistrationToken");
    }

    /// <summary>
    /// A used link has one answer, whatever was typed next to it (#1877).
    /// </summary>
    [Fact]
    public async Task Handle_AnAccountHasTheAddress_SaysSoAndNothingAboutTheFields()
    {
        // Arrange
        _store.FindByEmailAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new ApplicationUser { Email = Email });
        string token = _tokens.Create(Email, _clock.GetUtcNow());

        // Act
        Result result = await CreateSut().Handle(
            new CompleteRegistration.Command(token, "kasia 92", "weak"), CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Auth.UserAlreadyExistsByEmail");
    }

    [Theory]
    [MemberData(nameof(BrokenRules))]
    public async Task Handle_AFieldBreaksARule_NamesTheRule(string username, string password, string expectedMessage)
    {
        // Arrange
        string token = _tokens.Create(Email, _clock.GetUtcNow());

        // Act
        Result result = await CreateSut().Handle(
            new CompleteRegistration.Command(token, username, password), CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("CompleteRegistration.Validation");
        result.Error.Message.ShouldContain(expectedMessage);
    }

    public void Dispose()
    {
        _db.Dispose();
    }

    public CompleteRegistrationHandlerTests()
    {
        _tokens = new RegistrationLinkTokens(new EphemeralDataProtectionProvider(), _clock);
        _store.FindByEmailAsync(Arg.Any<string>(), Arg.Any<CancellationToken>()).Returns((ApplicationUser?)null);
    }

    private CompleteRegistration.Handler CreateSut()
    {
        UserManager<ApplicationUser> userManager = TestUserManager.Create(
            _store, Substitute.For<IUserTwoFactorTokenProvider<ApplicationUser>>());

        return new CompleteRegistration.Handler(
            new RegistrationLinkService(_tokens, userManager, Substitute.For<IEmailChangeRevertReservation>()),
            userManager,
            _db,
            new CompleteRegistration.CommandValidator(),
            NullLogger<CompleteRegistration.Handler>.Instance);
    }
}

using LotroKoniecDev.AuthSystem.API.Pages.Account;
using LotroKoniecDev.AuthSystem.API.Services.Accounts;
using LotroKoniecDev.AuthSystem.API.Services.ResponseTiming;
using LotroKoniecDev.AuthSystem.API.Tests.Unit.Shared;
using LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationUsers.Entities;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace LotroKoniecDev.AuthSystem.API.Tests.Unit.Pages.Account;

/// <summary>
/// Identity writes its errors in English, and the page must never print that text (#1076). Identity refuses
/// a good link only in a race, such as a second click while the first saves, so the store gives that answer.
/// </summary>
public sealed class ConfirmEmailModelTests
{
    private const string Email = "frodo@shire.me";
    private const string InvalidLinkTitle = "Link wygasł lub jest nieprawidłowy";
    private const string InvalidLinkMessage =
        "Link potwierdzający jest nieprawidłowy lub wygasł. Jeśli Twoje konto jest już aktywne, po prostu się zaloguj.";

    private static readonly TimeSpan CompletionTimeout = TimeSpan.FromSeconds(5);

    private readonly FakeTimeProvider _clock = new();
    private readonly CapturingLogger<ConfirmEmailModel> _logger = new();
    private readonly IUserEmailStore<ApplicationUser> _store = Substitute.For<IUserEmailStore<ApplicationUser>>();
    private readonly IUserTwoFactorTokenProvider<ApplicationUser> _tokenProvider =
        Substitute.For<IUserTwoFactorTokenProvider<ApplicationUser>>();

    [Theory]
    [InlineData("ConcurrencyFailure")]
    [InlineData("DuplicateEmail")]
    [InlineData("CodeThatIdentityAddsLater")]
    public async Task OnGet_ShouldSayInPolishThatTheConfirmationFailed_WhenIdentityRefusesAGoodLink(string code)
    {
        // Arrange
        ArrangeUnconfirmedAccount(linkVerifies: true);
        ArrangeSaveRefusal(code);
        ConfirmEmailModel sut = CreateSut();

        // Act
        await GetAsync(sut);

        // Assert
        sut.ErrorTitle.ShouldBe("Nie udało się potwierdzić adresu");
        sut.ErrorMessage.ShouldBe("Otwórz link z wiadomości jeszcze raz. Jeśli błąd się powtórzy, napisz do nas.");
    }

    /// <summary>
    /// The page hides Identity's text from the user, so the log is the only place that still names it.
    /// </summary>
    [Fact]
    public async Task OnGet_ShouldLogTheErrorCodesAsAWarning_WhenIdentityRefusesAGoodLink()
    {
        // Arrange
        ArrangeUnconfirmedAccount(linkVerifies: true);
        ArrangeSaveRefusal("ConcurrencyFailure");
        ConfirmEmailModel sut = CreateSut();

        // Act
        await GetAsync(sut);

        // Assert
        CapturingLogger<ConfirmEmailModel>.LogEntry entry = _logger.Entries.ShouldHaveSingleItem();
        entry.Level.ShouldBe(LogLevel.Warning);
        entry.EventId.ShouldBe(EventIds.EmailConfirmationFailed);
        entry.Message.ShouldContain("ConcurrencyFailure");
    }

    [Fact]
    public async Task OnGet_ShouldCallTheLinkDead_WhenTheLinkDoesNotVerify()
    {
        // Arrange
        ArrangeUnconfirmedAccount(linkVerifies: false);
        ConfirmEmailModel sut = CreateSut();

        // Act
        await GetAsync(sut);

        // Assert
        sut.ErrorTitle.ShouldBe(InvalidLinkTitle);
        sut.ErrorMessage.ShouldBe(InvalidLinkMessage);
    }

    /// <summary>
    /// An old or mistyped link is a normal result, so it is no Warning (#977).
    /// </summary>
    [Fact]
    public async Task OnGet_ShouldLogNothing_WhenTheLinkDoesNotVerify()
    {
        // Arrange
        ArrangeUnconfirmedAccount(linkVerifies: false);
        ConfirmEmailModel sut = CreateSut();

        // Act
        await GetAsync(sut);

        // Assert
        _logger.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task OnGet_ShouldCallTheLinkDead_WhenTheAddressHasNoAccount()
    {
        // Arrange
        _store
            .FindByEmailAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns((ApplicationUser?)null);
        ConfirmEmailModel sut = CreateSut();

        // Act
        await GetAsync(sut);

        // Assert
        sut.ErrorTitle.ShouldBe(InvalidLinkTitle);
        sut.ErrorMessage.ShouldBe(InvalidLinkMessage);
    }

    /// <summary>
    /// A mail program can cut the link, and such a link has no address or no token to check.
    /// </summary>
    [Theory]
    [InlineData(null, "mailed-token")]
    [InlineData("   ", "mailed-token")]
    [InlineData(Email, null)]
    [InlineData(Email, "   ")]
    public async Task OnGet_ShouldSayTheLinkIsNotValid_WhenTheAddressOrTheTokenIsMissing(string? email, string? token)
    {
        // Arrange
        ConfirmEmailModel sut = CreateSut();

        // Act
        Task getting = sut.OnGet(email, token);
        _clock.Advance(ResponseTimeFloors.AccountLookup);
        await getting.WaitAsync(CompletionTimeout);

        // Assert
        sut.ErrorMessage.ShouldBe("Link potwierdzający jest nieprawidłowy.");
    }

    [Fact]
    public async Task OnGet_ShouldWriteItsLogLineBeforeTheFloorEnds_WhenIdentityRefusesAGoodLink()
    {
        // Arrange
        ArrangeUnconfirmedAccount(linkVerifies: true);
        ArrangeSaveRefusal("ConcurrencyFailure");
        ConfirmEmailModel sut = CreateSut();

        // Act
        Task getting = sut.OnGet(Email, "mailed-token");
        bool answeredBeforeTheFloor = getting.IsCompleted;
        int[] loggedBeforeTheFloor = _logger.Entries.Select(entry => entry.EventId).ToArray();
        _clock.Advance(ResponseTimeFloors.AccountLookup);
        await getting.WaitAsync(CompletionTimeout);

        // Assert
        answeredBeforeTheFloor.ShouldBeFalse();
        loggedBeforeTheFloor.ShouldBe([EventIds.EmailConfirmationFailed]);
    }

    private void ArrangeUnconfirmedAccount(bool linkVerifies)
    {
        _store
            .FindByEmailAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new ApplicationUser { Id = Guid.NewGuid(), Email = Email });
        _tokenProvider
            .ValidateAsync(
                Arg.Any<string>(),
                Arg.Any<string>(),
                Arg.Any<UserManager<ApplicationUser>>(),
                Arg.Any<ApplicationUser>())
            .Returns(linkVerifies);
    }

    private void ArrangeSaveRefusal(string code) =>
        _store
            .UpdateAsync(Arg.Any<ApplicationUser>(), Arg.Any<CancellationToken>())
            .Returns(IdentityResult.Failed(new IdentityError
            {
                Code = code,
                Description = "Optimistic concurrency failure, object has been modified."
            }));

    private async Task GetAsync(ConfirmEmailModel sut)
    {
        Task getting = sut.OnGet(Email, "mailed-token");
        _clock.Advance(ResponseTimeFloors.AccountLookup);
        await getting.WaitAsync(CompletionTimeout);
    }

    private ConfirmEmailModel CreateSut()
    {
        EmailConfirmationService emailConfirmationService = new(
            TestUserManager.Create(_store, _tokenProvider), new ResponseTimeFloor(_clock));

        return new ConfirmEmailModel(emailConfirmationService, _logger);
    }
}

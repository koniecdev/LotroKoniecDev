using LotroKoniecDev.AuthSystem.API.Pages.Account;
using LotroKoniecDev.AuthSystem.API.Services.Accounts;
using LotroKoniecDev.AuthSystem.API.Services.ResponseTiming;
using LotroKoniecDev.AuthSystem.API.Services.Sessions;
using LotroKoniecDev.AuthSystem.API.Tests.Unit.Shared;
using LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationUsers.Entities;
using LotroKoniecDev.AuthSystem.Persistence.Identity;
using LotroKoniecDev.SharedKernel.Constants;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using NSubstitute;

namespace LotroKoniecDev.AuthSystem.API.Tests.Unit.Pages.Account;

/// <summary>
/// Identity writes its errors in English, and the page must never print that text (#1076). A refusal from
/// the save comes only in a race, so the store gives it here.
/// </summary>
public sealed class ResetPasswordModelTests
{
    private const string Email = "frodo@shire.me";
    private const string NewPassword = "NewPass99!";
    private const string GeneralMessage = "Spróbuj jeszcze raz. Jeśli błąd się powtórzy, napisz do nas.";

    private static readonly TimeSpan CompletionTimeout = TimeSpan.FromSeconds(5);

    private readonly FakeTimeProvider _clock = new();
    private readonly CapturingLogger<ResetPasswordModel> _logger = new();
    private readonly IUserStore<ApplicationUser> _store = Substitute.For<
        IUserEmailStore<ApplicationUser>,
        IUserPasswordStore<ApplicationUser>>();
    private readonly IUserTwoFactorTokenProvider<ApplicationUser> _tokenProvider =
        Substitute.For<IUserTwoFactorTokenProvider<ApplicationUser>>();

    [Theory]
    [InlineData("ConcurrencyFailure")]
    [InlineData("DuplicateEmail")]
    [InlineData("CodeThatIdentityAddsLater")]
    public async Task OnPostAsync_ShouldShowTheGeneralPolishMessage_WhenIdentityRefusesWithACodeThePageDoesNotKnow(
        string code)
    {
        // Arrange
        ArrangeAccountWithAGoodLink();
        ArrangeSaveRefusal(code);
        ResetPasswordModel sut = CreatePostingSut();

        // Act
        await PostAsync(sut);

        // Assert
        sut.ErrorMessage.ShouldBe(GeneralMessage);
    }

    [Fact]
    public async Task OnPostAsync_ShouldShowTheGeneralMessageOnce_WhenSeveralCodesHaveNoPolishText()
    {
        // Arrange
        ArrangeAccountWithAGoodLink();
        ArrangeSaveRefusal("InvalidUserName", "DuplicateEmail");
        ResetPasswordModel sut = CreatePostingSut();

        // Act
        await PostAsync(sut);

        // Assert
        sut.ErrorMessage.ShouldBe(GeneralMessage);
    }

    /// <summary>
    /// The page hides Identity's text from the user, so the log is the only place that still names it.
    /// </summary>
    [Fact]
    public async Task OnPostAsync_ShouldLogTheCodesAsAWarning_WhenIdentityRefusesWithCodesThePageDoesNotKnow()
    {
        // Arrange
        ArrangeAccountWithAGoodLink();
        ArrangeSaveRefusal("InvalidUserName", "DuplicateEmail");
        ResetPasswordModel sut = CreatePostingSut();

        // Act
        await PostAsync(sut);

        // Assert
        CapturingLogger<ResetPasswordModel>.LogEntry entry = _logger.Entries.ShouldHaveSingleItem();
        entry.Level.ShouldBe(LogLevel.Warning);
        entry.EventId.ShouldBe(EventIds.ResetPasswordFailed);
        entry.Message.ShouldContain("InvalidUserName, DuplicateEmail");
    }

    /// <summary>
    /// A broken password rule is the normal result of what the user typed, so it is no Warning (#977).
    /// </summary>
    [Fact]
    public async Task OnPostAsync_ShouldLogNothing_WhenThePasswordBreaksARule()
    {
        // Arrange
        ArrangeAccountWithAGoodLink();
        ResetPasswordModel sut = CreatePostingSut(
            new string('x', PasswordConstants.MaxLength + 1), new PasswordMaxLengthValidator());

        // Act
        await PostAsync(sut);

        // Assert
        sut.ErrorMessage.ShouldBe("Hasło może mieć co najwyżej 128 znaków.");
        _logger.Entries.ShouldBeEmpty();
    }

    /// <summary>
    /// The general message asks for another try, so the form has to stay for it.
    /// </summary>
    [Fact]
    public async Task OnPostAsync_ShouldKeepTheForm_WhenIdentityRefusesWithACodeThePageDoesNotKnow()
    {
        // Arrange
        ArrangeAccountWithAGoodLink();
        ArrangeSaveRefusal("ConcurrencyFailure");
        ResetPasswordModel sut = CreatePostingSut();

        // Act
        await PostAsync(sut);

        // Assert
        sut.TokenInvalid.ShouldBeFalse();
    }

    /// <summary>
    /// Only a real account causes this line, so writing it after the floor would show in the time of the
    /// answer (ADR-0059).
    /// </summary>
    [Fact]
    public async Task OnPostAsync_ShouldWriteItsLogLineBeforeTheFloorEnds_WhenTheDeletionIsScheduled()
    {
        // Arrange
        ArrangeAccountWithAGoodLink(deletionScheduledAt: _clock.GetUtcNow());
        ResetPasswordModel sut = CreatePostingSut();

        // Act
        Task<IActionResult> posting = sut.OnPostAsync();
        bool answeredBeforeTheFloor = posting.IsCompleted;
        int[] loggedBeforeTheFloor = _logger.Entries.Select(entry => entry.EventId).ToArray();
        _clock.Advance(ResponseTimeFloors.AccountLookup);
        await posting.WaitAsync(CompletionTimeout);

        // Assert
        answeredBeforeTheFloor.ShouldBeFalse();
        loggedBeforeTheFloor.ShouldBe([EventIds.ResetPasswordDeletionScheduled]);
    }

    private void ArrangeAccountWithAGoodLink(DateTimeOffset? deletionScheduledAt = null)
    {
        ((IUserEmailStore<ApplicationUser>)_store)
            .FindByEmailAsync(Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(new ApplicationUser
            {
                Id = Guid.NewGuid(),
                Email = Email,
                DeletionScheduledAt = deletionScheduledAt
            });
        _tokenProvider
            .ValidateAsync(
                Arg.Any<string>(),
                Arg.Any<string>(),
                Arg.Any<UserManager<ApplicationUser>>(),
                Arg.Any<ApplicationUser>())
            .Returns(true);
    }

    private void ArrangeSaveRefusal(params string[] codes) =>
        _store
            .UpdateAsync(Arg.Any<ApplicationUser>(), Arg.Any<CancellationToken>())
            .Returns(IdentityResult.Failed(codes
                .Select(code => new IdentityError
                {
                    Code = code,
                    Description = "Optimistic concurrency failure, object has been modified."
                })
                .ToArray()));

    private async Task PostAsync(ResetPasswordModel sut)
    {
        Task<IActionResult> posting = sut.OnPostAsync();
        _clock.Advance(ResponseTimeFloors.AccountLookup);
        await posting.WaitAsync(CompletionTimeout);
    }

    private ResetPasswordModel CreatePostingSut(
        string newPassword = NewPassword,
        params IPasswordValidator<ApplicationUser>[] passwordValidators)
    {
        PasswordResetService passwordResetService = new(
            TestUserManager.Create(_store, _tokenProvider, passwordValidators),
            Substitute.For<IUserSessionRevoker>(),
            new ResponseTimeFloor(_clock),
            _clock);

        return new ResetPasswordModel(passwordResetService, _logger)
        {
            PageContext = new PageContext { HttpContext = new DefaultHttpContext() },
            Email = Email,
            Token = "mailed-token",
            NewPassword = newPassword,
            ConfirmPassword = newPassword
        };
    }
}

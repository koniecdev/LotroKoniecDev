using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using LotroKoniecDev.AuthSystem.API.Features.Auth;
using LotroKoniecDev.AuthSystem.API.Outbox;
using LotroKoniecDev.AuthSystem.API.Services.Accounts;
using LotroKoniecDev.AuthSystem.API.Services.Sessions;
using LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationUsers.Entities;
using LotroKoniecDev.AuthSystem.Persistence.DbContexts;
using LotroKoniecDev.AuthSystem.API.Tests.Unit.Shared;
using LotroKoniecDev.AuthSystem.Persistence.Identity;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Shouldly;

namespace LotroKoniecDev.AuthSystem.API.Tests.Unit.Features.Auth;

/// <summary>
/// Every refusal of the revert handler is pinned here, because it decides whether a stolen account can be
/// taken back.
/// </summary>
public sealed class RevertEmailChangeHandlerTests
{
    private const string PreviousEmail = "frodo@shire.me";
    private const string CurrentEmail = "attacker@mordor.example";

    private readonly UserManager<ApplicationUser> _userManager = CreateUserManager();
    private readonly AuthDbContext _db = CreateDetachedDbContext();
    private readonly IUserSessionRevoker _sessionRevoker = Substitute.For<IUserSessionRevoker>();
    private readonly RecordingSecurityEvents _securityEvents;

    public RevertEmailChangeHandlerTests()
    {
        _securityEvents = new RecordingSecurityEvents(_db);
        _userManager.NormalizeEmail(Arg.Any<string?>())
            .Returns(callInfo => callInfo.Arg<string?>()?.ToUpperInvariant());
    }

    [Fact]
    public async Task Handle_MalformedUserId_RefusesWithoutTouchingTheStore()
    {
        // Identity converts the id to the key type before it queries, so a non-GUID would throw inside
        // the store. The validator has to stop it first.
        RevertEmailChange.Handler sut = CreateSut();

        SharedKernel.Monads.Result<RevertEmailChange.RevertedEmailChange> result = await sut.Handle(
            CommandFor("not-a-guid"), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        await _userManager.DidNotReceiveWithAnyArgs().FindByIdAsync(default!);
    }

    [Fact]
    public async Task Handle_UnknownUser_RefusesWithTheSameErrorAsABadToken()
    {
        Guid userId = Guid.NewGuid();
        _userManager.FindByIdAsync(userId.ToString()).Returns((ApplicationUser?)null);
        RevertEmailChange.Handler sut = CreateSut();

        SharedKernel.Monads.Result<RevertEmailChange.RevertedEmailChange> result = await sut.Handle(
            CommandFor(userId.ToString()), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Auth.InvalidEmailChangeToken");
    }

    [Fact]
    public async Task Handle_InvalidToken_RefusesAndLeavesTheAccountAlone()
    {
        ApplicationUser user = CreateUser();
        StubUser(user, tokenValid: false);
        RevertEmailChange.Handler sut = CreateSut();

        SharedKernel.Monads.Result<RevertEmailChange.RevertedEmailChange> result = await sut.Handle(
            CommandFor(user.Id.ToString()), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        user.Email.ShouldBe(CurrentEmail);
        user.PasswordHash.ShouldNotBeNull();
    }

    [Fact]
    public async Task Handle_NothingArmed_RefusesEvenWithAValidToken()
    {
        // A revert may only go where an earlier change armed it; a token alone must not invent a target.
        ApplicationUser user = CreateUser();
        user.EmailChangeRevertTo = null;
        StubUser(user, tokenValid: true);
        RevertEmailChange.Handler sut = CreateSut();

        SharedKernel.Monads.Result<RevertEmailChange.RevertedEmailChange> result = await sut.Handle(
            CommandFor(user.Id.ToString()), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        user.Email.ShouldBe(CurrentEmail);
        user.PasswordHash.ShouldNotBeNull();
    }

    [Fact]
    public async Task Handle_LinkNamesADifferentAddressThanTheArmedOne_RestoresTheArmedOne()
    {
        // The link says where it came from; the row says where the account may go. If a token could
        // choose the destination, a second change in a chain would become an undo target of its own.
        ApplicationUser user = CreateUser();
        user.EmailChangeRevertTo = "chain-start@shire.me";
        StubUser(user, tokenValid: true);
        _userManager.FindByEmailAsync("chain-start@shire.me").Returns((ApplicationUser?)null);
        RevertEmailChange.Handler sut = CreateSut();

        SharedKernel.Monads.Result<RevertEmailChange.RevertedEmailChange> result = await sut.Handle(
            CommandFor(user.Id.ToString()), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        user.Email.ShouldBe("chain-start@shire.me");
        result.Value.RestoredEmail.ShouldBe("chain-start@shire.me");
    }

    [Fact]
    public async Task Handle_AccountAlreadyBackOnTheArmedAddress_RefusesSoASecondClickDoesNothing()
    {
        // The token carries no security stamp, so this check is what stops a replay from clearing a
        // password the owner has already reset.
        ApplicationUser user = CreateUser();
        user.Email = PreviousEmail;
        StubUser(user, tokenValid: true);
        RevertEmailChange.Handler sut = CreateSut();

        SharedKernel.Monads.Result<RevertEmailChange.RevertedEmailChange> result = await sut.Handle(
            CommandFor(user.Id.ToString()), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        user.PasswordHash.ShouldNotBeNull();
    }

    [Fact]
    public async Task Handle_AccountMovedOnAgain_StillRevertsToThePreviousAddress()
    {
        // The takeover this guard exists for: the attacker changes the address twice, so the account no
        // longer sits where the token was issued against. The link still has to work.
        ApplicationUser user = CreateUser();
        user.Email = "third@example.com";
        StubUser(user, tokenValid: true);
        RevertEmailChange.Handler sut = CreateSut();

        SharedKernel.Monads.Result<RevertEmailChange.RevertedEmailChange> result = await sut.Handle(
            CommandFor(user.Id.ToString()), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        user.Email.ShouldBe(PreviousEmail);
        user.PasswordHash.ShouldBeNull();
    }

    [Fact]
    public async Task Handle_PreviousAddressTakenByAnotherAccount_RefusesAndKeepsThePassword()
    {
        // There is nowhere to go back to. Clearing the password anyway would lock the account out of
        // both addresses at once.
        ApplicationUser user = CreateUser();
        StubUser(user, tokenValid: true);
        _userManager.FindByEmailAsync(PreviousEmail).Returns(CreateUser());
        RevertEmailChange.Handler sut = CreateSut();

        SharedKernel.Monads.Result<RevertEmailChange.RevertedEmailChange> result = await sut.Handle(
            CommandFor(user.Id.ToString()), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Auth.UserAlreadyExistsByEmail");
        user.Email.ShouldBe(CurrentEmail);
        user.PasswordHash.ShouldNotBeNull();
    }

    [Fact]
    public async Task Handle_TheSameLinkLandedJustBeforeTheAddressCheck_SendsThisSubmitToThePasswordResetToo()
    {
        // A double click: the first submit lands after this one loaded the account. The undo is done, and
        // this visitor needs the reset too (#869).
        ApplicationUser user = CreateUser();
        StubUser(user, tokenValid: true);
        _userManager.FindByEmailAsync(PreviousEmail).Returns(user);
        ApplicationUser reverted = CreateRevertedCopyOf(user);
        _userManager.FindByIdAsync(user.Id.ToString()).Returns(user, reverted);
        _userManager.GeneratePasswordResetTokenAsync(reverted).Returns("fresh-reset-token");
        RevertEmailChange.Handler sut = CreateSut();

        SharedKernel.Monads.Result<RevertEmailChange.RevertedEmailChange> result = await sut.Handle(
            CommandFor(user.Id.ToString()), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.RestoredEmail.ShouldBe(PreviousEmail);
        result.Value.PasswordResetToken.ShouldBe("fresh-reset-token");

        // The first submit may not have finished its own revoke yet, and nothing in the return value
        // shows whether this one ended the sessions, so it is asserted here.
        await _sessionRevoker.Received(1).RevokeAllAsync(user.Id.ToString());
    }

    [Fact]
    public async Task Handle_ItsOwnAccountGotBackThereWithoutAnUndo_RefusesAsASpentLink()
    {
        // The owner confirmed a change back to the armed address while this link was open. That settles
        // the chain and keeps the password, so there is no undo to report and no reset to hand out.
        ApplicationUser user = CreateUser();
        StubUser(user, tokenValid: true);
        _userManager.FindByEmailAsync(PreviousEmail).Returns(user);
        ApplicationUser settled = CreateUser(user.Id);
        settled.Email = PreviousEmail;
        settled.DisarmEmailChangeRevert();
        _userManager.FindByIdAsync(user.Id.ToString()).Returns(user, settled);
        RevertEmailChange.Handler sut = CreateSut();

        SharedKernel.Monads.Result<RevertEmailChange.RevertedEmailChange> result = await sut.Handle(
            CommandFor(user.Id.ToString()), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Auth.InvalidEmailChangeToken");
    }

    [Fact]
    public async Task Handle_ValidToken_RestoresTheAddressConfirmsItAndEndsEverySession()
    {
        ApplicationUser user = CreateUser();
        StubUser(user, tokenValid: true);
        string stampBefore = user.SecurityStamp!;
        RevertEmailChange.Handler sut = CreateSut();

        SharedKernel.Monads.Result<RevertEmailChange.RevertedEmailChange> result = await sut.Handle(
            CommandFor(user.Id.ToString()), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.RestoredEmail.ShouldBe(PreviousEmail);
        user.Email.ShouldBe(PreviousEmail);
        user.EmailConfirmed.ShouldBeTrue();
        user.PasswordHash.ShouldBeNull();
        user.SecurityStamp.ShouldNotBe(stampBefore);

        // Retires every link so far and disarms the chain. All three revert fields go together, or a
        // leftover reservation would keep the address blocked (#684).
        user.EmailChangeRevertStamp.ShouldNotBeNull();
        user.EmailChangeRevertTo.ShouldBeNull();
        user.NormalizedEmailChangeRevertTo.ShouldBeNull();
        user.EmailChangeRevertArmedAt.ShouldBeNull();

        // Revoking the OpenIddict artifacts leaves no trace in the return value, so it is asserted here.
        await _sessionRevoker.Received(1).RevokeAllAsync(user.Id.ToString());
    }

    [Fact]
    public async Task Handle_PersistenceRefusesTheUpdate_ReportsFailure()
    {
        ApplicationUser user = CreateUser();
        StubUser(user, tokenValid: true);
        StubTheStoredRowAfterARefusedSave(user);
        _userManager.UpdateAsync(user).Returns(IdentityResult.Failed(new IdentityError
        {
            Code = "ConcurrencyFailure",
            Description = "Optimistic concurrency failure."
        }));
        RevertEmailChange.Handler sut = CreateSut();

        SharedKernel.Monads.Result<RevertEmailChange.RevertedEmailChange> result = await sut.Handle(
            CommandFor(user.Id.ToString()), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Auth.EmailChangeFailed");
    }

    [Fact]
    public async Task Handle_TheSameLinkLandedJustBeforeTheSave_SendsThisSubmitToThePasswordResetToo()
    {
        // A double click: the first submit's save moved the concurrency stamp, so this one is refused.
        // The undo is done all the same, so this is not a failure to try again (#869).
        ApplicationUser user = CreateUser();
        StubUser(user, tokenValid: true);
        ApplicationUser reverted = CreateRevertedCopyOf(user);
        _userManager.FindByIdAsync(user.Id.ToString()).Returns(user, reverted);
        _userManager.GeneratePasswordResetTokenAsync(reverted).Returns("fresh-reset-token");
        _userManager.UpdateAsync(user).Returns(IdentityResult.Failed(new IdentityError
        {
            Code = "ConcurrencyFailure",
            Description = "Optimistic concurrency failure."
        }));
        RevertEmailChange.Handler sut = CreateSut();

        SharedKernel.Monads.Result<RevertEmailChange.RevertedEmailChange> result = await sut.Handle(
            CommandFor(user.Id.ToString()), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        result.Value.RestoredEmail.ShouldBe(PreviousEmail);
        result.Value.PasswordResetToken.ShouldBe("fresh-reset-token");

        // The first submit may not have finished its own revoke yet, and nothing in the return value
        // shows whether this one ended the sessions, so it is asserted here.
        await _sessionRevoker.Received(1).RevokeAllAsync(user.Id.ToString());
    }

    [Fact]
    public async Task Handle_IdentityFindsThePreviousAddressTakenOnSave_RefusesAsAddressTaken()
    {
        // Another account took the address between the handler's lookup and Identity's own one (#866).
        ApplicationUser user = CreateUser();
        StubUser(user, tokenValid: true);
        _userManager.UpdateAsync(user).Returns(IdentityResult.Failed(new IdentityError
        {
            Code = nameof(IdentityErrorDescriber.DuplicateEmail),
            Description = $"Email '{PreviousEmail}' is already taken."
        }));
        RevertEmailChange.Handler sut = CreateSut();

        SharedKernel.Monads.Result<RevertEmailChange.RevertedEmailChange> result = await sut.Handle(
            CommandFor(user.Id.ToString()), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Auth.UserAlreadyExistsByEmail");
    }

    [Fact]
    public async Task Handle_IdentityRefusesTheSaveForATakenAddressAndAnotherReason_ReportsFailure()
    {
        // The save would fail on a free address too, so it is not a lost race and must not hide as one.
        ApplicationUser user = CreateUser();
        StubUser(user, tokenValid: true);
        StubTheStoredRowAfterARefusedSave(user);
        _userManager.UpdateAsync(user).Returns(IdentityResult.Failed(
            new IdentityError
            {
                Code = nameof(IdentityErrorDescriber.InvalidUserName),
                Description = "Username is invalid."
            },
            new IdentityError
            {
                Code = nameof(IdentityErrorDescriber.DuplicateEmail),
                Description = $"Email '{PreviousEmail}' is already taken."
            }));
        RevertEmailChange.Handler sut = CreateSut();

        SharedKernel.Monads.Result<RevertEmailChange.RevertedEmailChange> result = await sut.Handle(
            CommandFor(user.Id.ToString()), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Auth.EmailChangeFailed");
    }

    [Fact]
    public async Task Handle_AccountHasADeletionScheduled_CancelsItInsteadOfLeavingTheAccountToBeErased()
    {
        // Rotating the stamp kills the ADR-0031 cancel link, which went to the taken-over address, so a
        // revert without the cancel would hand the erasure to the attacker.
        ApplicationUser user = CreateUser();
        user.DeletionScheduledAt = new DateTimeOffset(2026, 8, 20, 12, 0, 0, TimeSpan.Zero);
        user.LockoutEnd = new DateTimeOffset(2026, 9, 3, 12, 0, 0, TimeSpan.Zero);
        user.AccessFailedCount = 4;
        StubUser(user, tokenValid: true);
        RevertEmailChange.Handler sut = CreateSut();

        SharedKernel.Monads.Result<RevertEmailChange.RevertedEmailChange> result = await sut.Handle(
            CommandFor(user.Id.ToString()), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        user.Email.ShouldBe(PreviousEmail);
        user.DeletionScheduledAt.ShouldBeNull();
        user.LockoutEnd.ShouldBeNull();
        user.AccessFailedCount.ShouldBe(0);

        // ADR-0031 wants every cancellation announced, and the notice has to ride the same save.
        _db.ChangeTracker.Entries<Persistence.Outbox.OutboxMessage>()
            .Count(entry => entry.Entity.Type == nameof(AccountDeletionCancelled))
            .ShouldBe(1);
    }

    /// <summary>
    /// Another account holds a live undo to the previous address while this link still works: the token
    /// outlives the reservation (ADR-0048). The user validator refuses the move (#905), and the answer is
    /// the taken-address one, which keeps the password.
    /// </summary>
    [Fact]
    public async Task Handle_TheSaveIsRefusedForAReservedPreviousAddress_RefusesAsAddressTaken()
    {
        ApplicationUser user = CreateUser();
        StubUser(user, tokenValid: true);
        StubTheStoredRowAfterARefusedSave(user);
        _userManager.UpdateAsync(user).Returns(ReservedAddressFailure());
        RevertEmailChange.Handler sut = CreateSut();

        SharedKernel.Monads.Result<RevertEmailChange.RevertedEmailChange> result = await sut.Handle(
            CommandFor(user.Id.ToString()), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Auth.UserAlreadyExistsByEmail");
    }

    /// <summary>
    /// Its own line, because "lost a race" would send an operator after a race that never happened.
    /// </summary>
    [Fact]
    public async Task Handle_TheSaveIsRefusedForAReservedPreviousAddress_LogsTheReservedAddressWarning()
    {
        ApplicationUser user = CreateUser();
        StubUser(user, tokenValid: true);
        StubTheStoredRowAfterARefusedSave(user);
        _userManager.UpdateAsync(user).Returns(ReservedAddressFailure());
        CapturingLogger<RevertEmailChange.Handler> logger = new();
        RevertEmailChange.Handler sut = CreateSut(logger);

        await sut.Handle(CommandFor(user.Id.ToString()), CancellationToken.None);

        CapturingLogger<RevertEmailChange.Handler>.LogEntry entry = logger.Entries.ShouldHaveSingleItem();
        entry.EventId.ShouldBe(EventIds.EmailChangeRevertAddressReserved);
        entry.Level.ShouldBe(LogLevel.Warning);
    }

    private static RevertEmailChange.Command CommandFor(string userId) =>
        new(userId, PreviousEmail, CurrentEmail, "revert-token", "203.0.113.7", "xunit");

    private void StubUser(ApplicationUser user, bool tokenValid)
    {
        _userManager.FindByIdAsync(user.Id.ToString()).Returns(user);
        _userManager.FindByEmailAsync(PreviousEmail).Returns((ApplicationUser?)null);
        _userManager.VerifyUserTokenAsync(
                user,
                EmailChangeRevertTokenProvider.ProviderName,
                EmailChangeRevertTokenProvider.PurposeFor(PreviousEmail, CurrentEmail),
                Arg.Any<string>())
            .Returns(tokenValid);
        _userManager.UpdateAsync(user).Returns(IdentityResult.Success);
        _userManager.GeneratePasswordResetTokenAsync(user).Returns("reset-token");
    }

    /// <summary>
    /// After a refused save the handler reads the account again. The store still holds the old row
    /// then, not the instance the handler already changed in memory.
    /// </summary>
    private void StubTheStoredRowAfterARefusedSave(ApplicationUser user) =>
        _userManager.FindByIdAsync(user.Id.ToString()).Returns(user, CreateUser(user.Id));

    /// <summary>The row an undo leaves behind: the previous address, a disarmed chain, no password.</summary>
    private static ApplicationUser CreateRevertedCopyOf(ApplicationUser user)
    {
        ApplicationUser reverted = CreateUser(user.Id);
        reverted.Email = PreviousEmail;
        reverted.EmailConfirmed = true;
        reverted.PasswordHash = null;
        reverted.DisarmEmailChangeRevert();
        return reverted;
    }

    private static IdentityResult ReservedAddressFailure() =>
        IdentityResult.Failed(new IdentityError
        {
            Code = EmailChangeRevertReservationValidator.ErrorCode,
            Description = "This e-mail address is already taken."
        });

    private RevertEmailChange.Handler CreateSut(ILogger<RevertEmailChange.Handler>? logger = null) =>
        new(
            _userManager,
            _db,
            new OutboxWriter(_db, TimeProvider.System),
            _sessionRevoker,
            _securityEvents.Writer,
            new RevertEmailChange.CommandValidator(),
            logger ?? NullLogger<RevertEmailChange.Handler>.Instance);

    private static ApplicationUser CreateUser(Guid? id = null) =>
        new()
        {
            Id = id ?? Guid.NewGuid(),
            UserName = "frodo",
            Email = CurrentEmail,
            PasswordHash = "hashed",
            SecurityStamp = Guid.NewGuid().ToString(),
            EmailChangeRevertTo = PreviousEmail
        };

    /// <summary>
    /// The handler and its outbox writer only track rows here and clear the change tracker, which needs
    /// no connection, so the suite stays pure: nothing here opens a socket or a file.
    /// </summary>
    private static AuthDbContext CreateDetachedDbContext() =>
        new(new DbContextOptionsBuilder<AuthDbContext>()
            .UseNpgsql("Host=unit-test;Database=none;Username=none;Password=none")
            .Options);

    private static UserManager<ApplicationUser> CreateUserManager() =>
        Substitute.For<UserManager<ApplicationUser>>(
            Substitute.For<IUserStore<ApplicationUser>>(),
            null!, null!, null!, null!, null!, null!, null!, null!);
}

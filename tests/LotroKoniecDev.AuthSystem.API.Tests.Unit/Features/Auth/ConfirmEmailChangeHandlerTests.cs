using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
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
/// What the confirm handler answers when the account moved after it loaded it: a second submit of the
/// same link finds the change already done, and anything else must not be reported as done (#869). And
/// which undo a change leaves on the row, on both sides of the end of an earlier one (#1789). The rest of
/// the flow is covered end to end by the integration suite.
/// </summary>
public sealed class ConfirmEmailChangeHandlerTests
{
    private const string CurrentEmail = "frodo@shire.me";
    private const string NewEmail = "frodo@rivendell.me";
    private const string FirstEmail = "frodo@bag-end.me";

    private static readonly DateTimeOffset ArmedAt = new(2026, 11, 3, 9, 30, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _clock = new(ArmedAt);
    private readonly EmailChangeRevertWindow _revertWindow =
        new(Microsoft.Extensions.Options.Options.Create(new EmailChangeRevertTokenProviderOptions()));
    private readonly UserManager<ApplicationUser> _userManager = CreateUserManager();
    private readonly AuthDbContext _db = CreateDetachedDbContext();
    private readonly IUserSessionRevoker _sessionRevoker = Substitute.For<IUserSessionRevoker>();

    public ConfirmEmailChangeHandlerTests()
    {
        _userManager.NormalizeEmail(Arg.Any<string?>())
            .Returns(callInfo => callInfo.Arg<string?>()?.ToUpperInvariant());
    }

    [Fact]
    public async Task Handle_TheSameLinkLandedJustBeforeTheAddressCheck_AnswersDoneAndEndsTheSessions()
    {
        // A double click: the first submit lands after this one loaded the account, so the address lookup
        // finds this very account.
        ApplicationUser user = CreateUser();
        StubUser(user);
        _userManager.FindByEmailAsync(NewEmail).Returns(user);
        _userManager.FindByIdAsync(user.Id.ToString()).Returns(user, CreateAppliedCopyOf(user));
        ConfirmEmailChange.Handler sut = CreateSut();

        SharedKernel.Monads.Result result = await sut.Handle(CommandFor(user.Id), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();

        // The first submit may not have finished its own revoke yet, and nothing in the return value
        // shows whether this one ended the sessions, so it is asserted here.
        await _sessionRevoker.Received(1).RevokeAllAsync(user.Id.ToString());
    }

    [Fact]
    public async Task Handle_TheSameLinkLandedJustBeforeTheSave_AnswersDoneAndEndsTheSessions()
    {
        // The first submit's save moved the concurrency stamp, so this one is refused, but the change is done.
        ApplicationUser user = CreateUser();
        StubUser(user);
        _userManager.FindByIdAsync(user.Id.ToString()).Returns(user, CreateAppliedCopyOf(user));
        _userManager.UpdateAsync(user).Returns(ConcurrencyFailure());
        ConfirmEmailChange.Handler sut = CreateSut();

        SharedKernel.Monads.Result result = await sut.Handle(CommandFor(user.Id), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        await _sessionRevoker.Received(1).RevokeAllAsync(user.Id.ToString());
    }

    [Fact]
    public async Task Handle_AnotherSaveLandedJustBeforeTheSave_ReportsAFailedSave()
    {
        // A failed login saved the account in between. Nothing moved, so the visitor is asked to try again.
        ApplicationUser user = CreateUser();
        StubUser(user);
        _userManager.FindByIdAsync(user.Id.ToString()).Returns(user, CreateUser(user.Id));
        _userManager.UpdateAsync(user).Returns(ConcurrencyFailure());
        ConfirmEmailChange.Handler sut = CreateSut();

        SharedKernel.Monads.Result result = await sut.Handle(CommandFor(user.Id), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Auth.EmailChangeFailed");
    }

    [Fact]
    public async Task Handle_AnUndoPutTheAccountOnTheSameAddress_RefusesAsASpentLink()
    {
        // The confirm link and the undo link can both sit in one mailbox. An undo that lands first also puts
        // the account on this address, but it clears the password, so "done" would hide that the password
        // is gone. Its new security stamp has spent this link anyway.
        ApplicationUser user = CreateUser();
        StubUser(user);
        _userManager.FindByEmailAsync(NewEmail).Returns(user);
        ApplicationUser undone = CreateAppliedCopyOf(user);
        undone.PasswordHash = null;
        _userManager.FindByIdAsync(user.Id.ToString()).Returns(user, undone);
        ConfirmEmailChange.Handler sut = CreateSut();

        SharedKernel.Monads.Result result = await sut.Handle(CommandFor(user.Id), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Auth.InvalidEmailChangeToken");
    }

    [Fact]
    public async Task Handle_AnotherAccountOwnsTheAddress_RefusesAsTaken()
    {
        ApplicationUser user = CreateUser();
        StubUser(user);
        _userManager.FindByEmailAsync(NewEmail).Returns(CreateUser());
        ConfirmEmailChange.Handler sut = CreateSut();

        SharedKernel.Monads.Result result = await sut.Handle(CommandFor(user.Id), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Auth.UserAlreadyExistsByEmail");
    }

    [Fact]
    public async Task Handle_TheSaveIsRefusedForAReservedAddress_RefusesAsTaken()
    {
        ApplicationUser user = CreateUser();
        StubUser(user);
        StubTheStoredRowAfterARefusedSave(user);
        _userManager.UpdateAsync(user).Returns(ReservedAddressFailure());
        ConfirmEmailChange.Handler sut = CreateSut();

        SharedKernel.Monads.Result result = await sut.Handle(CommandFor(user.Id), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Auth.UserAlreadyExistsByEmail");
    }

    [Fact]
    public async Task Handle_TheSaveIsRefusedForAReservedAddressAndAnotherReason_RefusesAsTaken()
    {
        ApplicationUser user = CreateUser();
        StubUser(user);
        StubTheStoredRowAfterARefusedSave(user);
        _userManager.UpdateAsync(user).Returns(IdentityResult.Failed(
            new IdentityError
            {
                Code = nameof(IdentityErrorDescriber.InvalidUserName),
                Description = "Username is invalid."
            },
            new IdentityError
            {
                Code = EmailChangeRevertReservationValidator.ErrorCode,
                Description = "This e-mail address is already taken."
            }));
        ConfirmEmailChange.Handler sut = CreateSut();

        SharedKernel.Monads.Result result = await sut.Handle(CommandFor(user.Id), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("Auth.UserAlreadyExistsByEmail");
    }

    /// <summary>The operator's only sign of a refusal the visitor sees as an ordinary taken address.</summary>
    [Fact]
    public async Task Handle_TheSaveIsRefusedForAReservedAddress_LogsTheReservedAddressWarning()
    {
        ApplicationUser user = CreateUser();
        StubUser(user);
        StubTheStoredRowAfterARefusedSave(user);
        _userManager.UpdateAsync(user).Returns(ReservedAddressFailure());
        CapturingLogger<ConfirmEmailChange.Handler> logger = new();
        ConfirmEmailChange.Handler sut = CreateSut(logger);

        await sut.Handle(CommandFor(user.Id), CancellationToken.None);

        CapturingLogger<ConfirmEmailChange.Handler>.LogEntry entry = logger.Entries.ShouldHaveSingleItem();
        entry.EventId.ShouldBe(EventIds.EmailChangeConfirmAddressReserved);
        entry.Level.ShouldBe(LogLevel.Warning);
    }

    [Fact]
    public async Task Handle_FirstChangeOfTheAccount_ArmsTheUndoWithItsOwnStamp()
    {
        ApplicationUser user = CreateUser();
        StubUser(user);
        ConfirmEmailChange.Handler sut = CreateSut();

        await sut.Handle(CommandFor(user.Id), CancellationToken.None);

        user.EmailChangeRevertTo.ShouldBe(CurrentEmail);
        user.NormalizedEmailChangeRevertTo.ShouldBe(CurrentEmail.ToUpperInvariant());
        user.EmailChangeRevertArmedAt.ShouldBe(ArmedAt);
        user.EmailChangeRevertStamp.ShouldNotBeNull();
    }

    [Theory]
    [InlineData(FirstEmail, 0)]
    [InlineData(FirstEmail, 1)]
    [InlineData(FirstEmail, 365 * TimeSpan.TicksPerDay)]
    [InlineData(NewEmail, 0)]
    [InlineData(NewEmail, 1)]
    [InlineData(NewEmail, 365 * TimeSpan.TicksPerDay)]
    public async Task Handle_TheEarlierUndoHasEnded_ArmsANewOneAtTheAddressTheAccountLeaves(
        string earlierTarget, long ticksAfterTheEnd)
    {
        // With NewEmail as the earlier target, the account moves back to the address its chain started from.
        ApplicationUser user = CreateUser();
        user.ArmEmailChangeRevert(earlierTarget, earlierTarget.ToUpperInvariant(), ArmedAt);
        Guid? earlierStamp = user.EmailChangeRevertStamp;
        StubUser(user);
        DateTimeOffset now = (ArmedAt + _revertWindow.Lifespan).AddTicks(ticksAfterTheEnd);
        _clock.SetUtcNow(now);
        ConfirmEmailChange.Handler sut = CreateSut();

        SharedKernel.Monads.Result result = await sut.Handle(CommandFor(user.Id), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        user.EmailChangeRevertTo.ShouldBe(CurrentEmail);
        user.NormalizedEmailChangeRevertTo.ShouldBe(CurrentEmail.ToUpperInvariant());
        user.EmailChangeRevertArmedAt.ShouldBe(now);

        // An old link that was mailed late may still hold a valid token, and the row decides where an undo
        // goes. Only a new stamp keeps that link from moving the account to the address armed here.
        user.EmailChangeRevertStamp.ShouldNotBeNull();
        user.EmailChangeRevertStamp.ShouldNotBe(earlierStamp);
    }

    [Theory]
    [InlineData(FirstEmail)]
    [InlineData(NewEmail)]
    public async Task Handle_TheEarlierUndoHasNoArmingTime_ArmsANewOneAtTheAddressTheAccountLeaves(
        string earlierTarget)
    {
        // A row armed before #684. Nobody can date its undo, so it counts as ended.
        ApplicationUser user = CreateUser();
        user.ArmEmailChangeRevert(earlierTarget, earlierTarget.ToUpperInvariant(), ArmedAt);
        user.EmailChangeRevertArmedAt = null;
        StubUser(user);
        ConfirmEmailChange.Handler sut = CreateSut();

        await sut.Handle(CommandFor(user.Id), CancellationToken.None);

        user.EmailChangeRevertTo.ShouldBe(CurrentEmail);
        user.EmailChangeRevertArmedAt.ShouldBe(ArmedAt);
    }

    [Fact]
    public async Task Handle_TheEarlierUndoWorksForOneMoreTick_LeavesItAsItIs()
    {
        ApplicationUser user = CreateUser();
        user.ArmEmailChangeRevert(FirstEmail, FirstEmail.ToUpperInvariant(), ArmedAt);
        Guid? earlierStamp = user.EmailChangeRevertStamp;
        StubUser(user);
        _clock.SetUtcNow((ArmedAt + _revertWindow.Lifespan).AddTicks(-1));
        ConfirmEmailChange.Handler sut = CreateSut();

        await sut.Handle(CommandFor(user.Id), CancellationToken.None);

        user.Email.ShouldBe(NewEmail);
        user.EmailChangeRevertTo.ShouldBe(FirstEmail);
        user.NormalizedEmailChangeRevertTo.ShouldBe(FirstEmail.ToUpperInvariant());
        user.EmailChangeRevertArmedAt.ShouldBe(ArmedAt);
        user.EmailChangeRevertStamp.ShouldBe(earlierStamp);
    }

    [Fact]
    public async Task Handle_BackOnTheFirstAddressWhileItsUndoWorksForOneMoreTick_SettlesTheChain()
    {
        ApplicationUser user = CreateUser();
        user.ArmEmailChangeRevert(NewEmail, NewEmail.ToUpperInvariant(), ArmedAt);
        Guid? earlierStamp = user.EmailChangeRevertStamp;
        StubUser(user);
        _clock.SetUtcNow((ArmedAt + _revertWindow.Lifespan).AddTicks(-1));
        ConfirmEmailChange.Handler sut = CreateSut();

        await sut.Handle(CommandFor(user.Id), CancellationToken.None);

        user.Email.ShouldBe(NewEmail);
        user.EmailChangeRevertTo.ShouldBeNull();
        user.NormalizedEmailChangeRevertTo.ShouldBeNull();
        user.EmailChangeRevertArmedAt.ShouldBeNull();
        user.EmailChangeRevertStamp.ShouldNotBe(earlierStamp);
    }

    private static ConfirmEmailChange.Command CommandFor(Guid userId) =>
        new(userId.ToString(), NewEmail, "confirm-token", "203.0.113.7", "xunit");

    private void StubUser(ApplicationUser user)
    {
        _userManager.FindByIdAsync(user.Id.ToString()).Returns(user);
        _userManager.FindByEmailAsync(NewEmail).Returns((ApplicationUser?)null);
        _userManager.VerifyUserTokenAsync(
                user,
                EmailChangeTokenProvider.ProviderName,
                EmailChangeTokenProvider.PurposeFor(NewEmail),
                Arg.Any<string>())
            .Returns(true);
        _userManager.UpdateAsync(user).Returns(IdentityResult.Success);
    }

    /// <summary>
    /// After a refused save the handler may read the account again. The store still holds the old row
    /// then, not the instance the handler already changed in memory.
    /// </summary>
    private void StubTheStoredRowAfterARefusedSave(ApplicationUser user) =>
        _userManager.FindByIdAsync(user.Id.ToString()).Returns(user, CreateUser(user.Id));

    private static IdentityResult ReservedAddressFailure() =>
        IdentityResult.Failed(new IdentityError
        {
            Code = EmailChangeRevertReservationValidator.ErrorCode,
            Description = "This e-mail address is already taken."
        });

    private static IdentityResult ConcurrencyFailure() =>
        IdentityResult.Failed(new IdentityError
        {
            Code = nameof(IdentityErrorDescriber.ConcurrencyFailure),
            Description = "Optimistic concurrency failure."
        });

    private ConfirmEmailChange.Handler CreateSut(ILogger<ConfirmEmailChange.Handler>? logger = null) =>
        new(
            _userManager,
            _db,
            new OutboxWriter(_db, _clock),
            _sessionRevoker,
            _revertWindow,
            _clock,
            new ConfirmEmailChange.CommandValidator(),
            logger ?? NullLogger<ConfirmEmailChange.Handler>.Instance);

    private static ApplicationUser CreateUser(Guid? id = null) =>
        new()
        {
            Id = id ?? Guid.NewGuid(),
            UserName = "frodo",
            Email = CurrentEmail,
            EmailConfirmed = true,
            PasswordHash = "hashed",
            SecurityStamp = Guid.NewGuid().ToString()
        };

    /// <summary>The row a landed confirm leaves behind: the new address, confirmed, password kept.</summary>
    private static ApplicationUser CreateAppliedCopyOf(ApplicationUser user)
    {
        ApplicationUser applied = CreateUser(user.Id);
        applied.Email = NewEmail;
        return applied;
    }

    /// <summary>
    /// The handler and its outbox writer only track rows here and clear the change tracker, which needs
    /// no connection, so the suite stays pure.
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

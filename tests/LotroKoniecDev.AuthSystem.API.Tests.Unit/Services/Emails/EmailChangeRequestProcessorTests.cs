using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;
using LotroKoniecDev.AuthSystem.API.Outbox;
using LotroKoniecDev.AuthSystem.API.Services.Accounts;
using LotroKoniecDev.AuthSystem.API.Services.Emails;
using LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationUsers.Entities;
using LotroKoniecDev.AuthSystem.Persistence.Identity;
using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Monads;
using NSubstitute;
using Shouldly;

namespace LotroKoniecDev.AuthSystem.API.Tests.Unit.Services.Emails;

public sealed class EmailChangeRequestProcessorTests
{
    private const string CurrentEmail = "frodo@shire.me";
    private const string NewEmail = "frodo@rivendell.example";
    private const string StampAtTheRequest = "stamp-at-the-request";
    private const string StampAfterAPasswordChange = "stamp-after-a-password-change";

    private static readonly DateTimeOffset ArmedAt = new(2026, 11, 3, 9, 30, 0, TimeSpan.Zero);

    private readonly FakeTimeProvider _clock = new(ArmedAt);
    private readonly EmailChangeRevertWindow _revertWindow =
        new(Microsoft.Extensions.Options.Options.Create(new EmailChangeRevertTokenProviderOptions()));
    private readonly UserManager<ApplicationUser> _userManager = CreateUserManager();
    private readonly IEmailChangeEmailSender _emailSender = Substitute.For<IEmailChangeEmailSender>();
    private readonly IEmailChangeRevertReservation _revertReservation = Substitute.For<IEmailChangeRevertReservation>();

    public EmailChangeRequestProcessorTests()
    {
        _userManager.NormalizeEmail(Arg.Any<string?>())
            .Returns(callInfo => callInfo.Arg<string?>()?.ToUpperInvariant());
        _userManager.FindByEmailAsync(Arg.Any<string>()).Returns((ApplicationUser?)null);

        // An unstubbed substitute gives every user the same empty stamp, so no stamp would ever change.
        _userManager.GetSecurityStampAsync(Arg.Any<ApplicationUser>())
            .Returns(callInfo => callInfo.Arg<ApplicationUser>().SecurityStamp!);
        _revertReservation.IsReservedAsync(Arg.Any<string>(), Arg.Any<Guid?>(), Arg.Any<CancellationToken>())
            .Returns(false);
    }

    [Fact]
    public async Task ProcessAsync_UserNoLongerExists_SucceedsWithoutSending()
    {
        Guid userId = Guid.NewGuid();
        _userManager.FindByIdAsync(userId.ToString()).Returns((ApplicationUser?)null);
        EmailChangeRequestProcessor sut = CreateSut();

        Result result = await sut.ProcessAsync(
            new EmailChangeRequested(userId, CurrentEmail, NewEmail, SecurityStampDigest.Of(StampAtTheRequest)),
            CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        await _emailSender.DidNotReceiveWithAnyArgs().SendVerificationAsync(default, default!, default!, default);
        await _emailSender.DidNotReceiveWithAnyArgs().SendChangeRequestedWarningAsync(default, default!, default!, default, default);
    }

    [Fact]
    public async Task ProcessAsync_AddressAlreadyMovedOn_SendsNothing()
    {
        // A late or replayed delivery. Every address change sets a new stamp too, and the moved address has
        // to win: a stamp check in front of it would still send the warning.
        ApplicationUser user = CreateUser();
        EmailChangeRequested message = RequestOf(user);
        user.Email = NewEmail;
        user.SecurityStamp = "stamp-after-the-move";
        _userManager.FindByIdAsync(user.Id.ToString()).Returns(user);
        EmailChangeRequestProcessor sut = CreateSut();

        Result result = await sut.ProcessAsync(message, CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        await _emailSender.DidNotReceiveWithAnyArgs().SendVerificationAsync(default, default!, default!, default);
        await _emailSender.DidNotReceiveWithAnyArgs().SendChangeRequestedWarningAsync(default, default!, default!, default, default);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task ProcessAsync_UserHasNoEmailAddress_SucceedsWithoutSending(string? email)
    {
        ApplicationUser user = CreateUser();
        user.Email = email;
        _userManager.FindByIdAsync(user.Id.ToString()).Returns(user);
        EmailChangeRequestProcessor sut = CreateSut();

        Result result = await sut.ProcessAsync(RequestOf(user), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        await _emailSender.DidNotReceiveWithAnyArgs().SendVerificationAsync(default, default!, default!, default);
    }

    [Fact]
    public async Task ProcessAsync_OpenRequest_SendsTheLinkToTheNewAddressAndTheWarningToTheOldOne()
    {
        ApplicationUser user = CreateUser();
        _userManager.FindByIdAsync(user.Id.ToString()).Returns(user);
        _userManager.GenerateUserTokenAsync(
                user,
                EmailChangeTokenProvider.ProviderName,
                EmailChangeTokenProvider.PurposeFor(NewEmail))
            .Returns("fresh-change-token");
        _emailSender.SendVerificationAsync(user.Id, NewEmail, "fresh-change-token", Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        _emailSender.SendChangeRequestedWarningAsync(user.Id, CurrentEmail, NewEmail, null, Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        EmailChangeRequestProcessor sut = CreateSut();

        Result result = await sut.ProcessAsync(RequestOf(user), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        await _emailSender.Received(1)
            .SendVerificationAsync(user.Id, NewEmail, "fresh-change-token", Arg.Any<CancellationToken>());
        await _emailSender.Received(1)
            .SendChangeRequestedWarningAsync(user.Id, CurrentEmail, NewEmail, null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProcessAsync_CurrentAddressDiffersOnlyByCase_StillTreatsTheRequestAsOpen()
    {
        ApplicationUser user = CreateUser();
        user.Email = "Frodo@Shire.ME";
        _userManager.FindByIdAsync(user.Id.ToString()).Returns(user);
        _emailSender.SendVerificationAsync(user.Id, NewEmail, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        _emailSender.SendChangeRequestedWarningAsync(
                user.Id, CurrentEmail, NewEmail, null, Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        EmailChangeRequestProcessor sut = CreateSut();

        Result result = await sut.ProcessAsync(RequestOf(user), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        await _emailSender.Received(1)
            .SendVerificationAsync(user.Id, NewEmail, Arg.Any<string>(), Arg.Any<CancellationToken>());
    }

    /// <summary>
    /// The warning goes first on every branch (#860): one that came only with a link would tell the requester
    /// the address was free.
    /// </summary>
    [Fact]
    public async Task ProcessAsync_OpenRequest_SendsTheWarningBeforeTheLink()
    {
        ApplicationUser user = CreateUser();
        _userManager.FindByIdAsync(user.Id.ToString()).Returns(user);
        _emailSender.SendVerificationAsync(user.Id, NewEmail, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        _emailSender.SendChangeRequestedWarningAsync(user.Id, CurrentEmail, NewEmail, null, Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        EmailChangeRequestProcessor sut = CreateSut();

        await sut.ProcessAsync(RequestOf(user), CancellationToken.None);

        Received.InOrder(() =>
        {
            _emailSender.SendChangeRequestedWarningAsync(user.Id, CurrentEmail, NewEmail, null, Arg.Any<CancellationToken>());
            _emailSender.SendVerificationAsync(user.Id, NewEmail, Arg.Any<string>(), Arg.Any<CancellationToken>());
        });
    }

    [Fact]
    public async Task ProcessAsync_NewAddressHasAnAccount_SendsTheWarningAndANoticeToItsOwnerButNoLink()
    {
        ApplicationUser user = CreateUser();
        ApplicationUser owner = new() { Id = Guid.NewGuid(), UserName = "sam", Email = NewEmail };
        _userManager.FindByIdAsync(user.Id.ToString()).Returns(user);
        _userManager.FindByEmailAsync(NewEmail).Returns(owner);
        _emailSender.SendChangeRequestedWarningAsync(user.Id, CurrentEmail, NewEmail, null, Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        _emailSender.SendAddressTakenNoticeAsync(owner.Id, NewEmail, Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        EmailChangeRequestProcessor sut = CreateSut();

        Result result = await sut.ProcessAsync(RequestOf(user), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        await _emailSender.Received(1)
            .SendChangeRequestedWarningAsync(user.Id, CurrentEmail, NewEmail, null, Arg.Any<CancellationToken>());
        await _emailSender.Received(1).SendAddressTakenNoticeAsync(owner.Id, NewEmail, Arg.Any<CancellationToken>());
        await _emailSender.DidNotReceiveWithAnyArgs().SendVerificationAsync(default, default!, default!, default);
    }

    [Fact]
    public async Task ProcessAsync_NoticeToTheOwnerOfTheNewAddressFails_AsksForARetry()
    {
        ApplicationUser user = CreateUser();
        ApplicationUser owner = new() { Id = Guid.NewGuid(), UserName = "sam", Email = NewEmail };
        _userManager.FindByIdAsync(user.Id.ToString()).Returns(user);
        _userManager.FindByEmailAsync(NewEmail).Returns(owner);
        Error smtpError = new("Email.SendFailed", "SMTP relay refused the message.");
        _emailSender.SendChangeRequestedWarningAsync(user.Id, CurrentEmail, NewEmail, null, Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        _emailSender.SendAddressTakenNoticeAsync(owner.Id, NewEmail, Arg.Any<CancellationToken>())
            .Returns(Result.Failure(smtpError));
        EmailChangeRequestProcessor sut = CreateSut();

        Result result = await sut.ProcessAsync(RequestOf(user), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(smtpError);
    }

    [Fact]
    public async Task ProcessAsync_NewAddressIsReserved_SendsOnlyTheWarning()
    {
        ApplicationUser user = CreateUser();
        _userManager.FindByIdAsync(user.Id.ToString()).Returns(user);
        _revertReservation.IsReservedAsync(NewEmail, user.Id, Arg.Any<CancellationToken>()).Returns(true);
        _emailSender.SendChangeRequestedWarningAsync(user.Id, CurrentEmail, NewEmail, null, Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        EmailChangeRequestProcessor sut = CreateSut();

        Result result = await sut.ProcessAsync(RequestOf(user), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        await _emailSender.Received(1)
            .SendChangeRequestedWarningAsync(user.Id, CurrentEmail, NewEmail, null, Arg.Any<CancellationToken>());
        await _emailSender.DidNotReceiveWithAnyArgs().SendVerificationAsync(default, default!, default!, default);
        await _emailSender.DidNotReceiveWithAnyArgs().SendAddressTakenNoticeAsync(default, default!, default);
    }

    [Fact]
    public async Task ProcessAsync_StampChangedAfterTheRequest_SendsOnlyTheWarning()
    {
        ApplicationUser user = CreateUser();
        EmailChangeRequested message = RequestOf(user);
        user.SecurityStamp = StampAfterAPasswordChange;
        _userManager.FindByIdAsync(user.Id.ToString()).Returns(user);
        StubSuccessfulSends();
        EmailChangeRequestProcessor sut = CreateSut();

        Result result = await sut.ProcessAsync(message, CancellationToken.None);

        // A failure would bring the message back, and every try would warn the owner again.
        result.IsSuccess.ShouldBeTrue();
        await _emailSender.Received(1).SendChangeRequestedWarningAsync(
            user.Id, CurrentEmail, NewEmail, null, Arg.Any<CancellationToken>());
        await _emailSender.DidNotReceiveWithAnyArgs().SendVerificationAsync(default, default!, default!, default);
    }

    /// <summary>
    /// The mail server is still down when the password has already changed. The warning always has to
    /// arrive, so the message must come back.
    /// </summary>
    [Fact]
    public async Task ProcessAsync_StampChangedAndWarningSendFails_AsksForARetry()
    {
        ApplicationUser user = CreateUser();
        EmailChangeRequested message = RequestOf(user);
        user.SecurityStamp = StampAfterAPasswordChange;
        _userManager.FindByIdAsync(user.Id.ToString()).Returns(user);
        Error smtpError = new("Email.SendFailed", "SMTP relay refused the message.");
        _emailSender.SendChangeRequestedWarningAsync(
                user.Id, CurrentEmail, NewEmail, null, Arg.Any<CancellationToken>())
            .Returns(Result.Failure(smtpError));
        EmailChangeRequestProcessor sut = CreateSut();

        Result result = await sut.ProcessAsync(message, CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(smtpError);
    }

    /// <summary>
    /// The likely case of #1799: the warning arrives, the link does not, and the owner changes the password
    /// as the warning says.
    /// </summary>
    [Fact]
    public async Task ProcessAsync_StampChangedAfterTheLinkFailed_SendsNoLinkOnTheSecondTry()
    {
        ApplicationUser user = CreateUser();
        EmailChangeRequested message = RequestOf(user);
        _userManager.FindByIdAsync(user.Id.ToString()).Returns(user);
        StubSuccessfulSends();
        _emailSender.SendVerificationAsync(user.Id, NewEmail, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result.Failure(new Error("Email.SendFailed", "SMTP relay refused the message.")));
        EmailChangeRequestProcessor sut = CreateSut();
        Result firstTry = await sut.ProcessAsync(message, CancellationToken.None);
        _emailSender.ClearReceivedCalls();
        user.SecurityStamp = StampAfterAPasswordChange;

        Result secondTry = await sut.ProcessAsync(message, CancellationToken.None);

        firstTry.IsFailure.ShouldBeTrue();
        secondTry.IsSuccess.ShouldBeTrue();
        await _emailSender.DidNotReceiveWithAnyArgs().SendVerificationAsync(default, default!, default!, default);
    }

    [Fact]
    public async Task ProcessAsync_StampChangedAndNewAddressHasAnAccount_StillSendsTheNoticeToItsOwner()
    {
        ApplicationUser user = CreateUser();
        ApplicationUser owner = new() { Id = Guid.NewGuid(), UserName = "sam", Email = NewEmail };
        EmailChangeRequested message = RequestOf(user);
        user.SecurityStamp = StampAfterAPasswordChange;
        _userManager.FindByIdAsync(user.Id.ToString()).Returns(user);
        _userManager.FindByEmailAsync(NewEmail).Returns(owner);
        StubSuccessfulSends();
        EmailChangeRequestProcessor sut = CreateSut();

        Result result = await sut.ProcessAsync(message, CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        await _emailSender.Received(1).SendChangeRequestedWarningAsync(
            user.Id, CurrentEmail, NewEmail, null, Arg.Any<CancellationToken>());
        await _emailSender.Received(1).SendAddressTakenNoticeAsync(owner.Id, NewEmail, Arg.Any<CancellationToken>());
        await _emailSender.DidNotReceiveWithAnyArgs().SendVerificationAsync(default, default!, default!, default);
    }

    /// <summary>
    /// The mail server fails on the notice after the password has changed. The owner of the taken address
    /// still has to learn about the try, so the message must come back.
    /// </summary>
    [Fact]
    public async Task ProcessAsync_StampChangedAndAddressTakenNoticeFails_AsksForARetry()
    {
        ApplicationUser user = CreateUser();
        ApplicationUser owner = new() { Id = Guid.NewGuid(), UserName = "sam", Email = NewEmail };
        EmailChangeRequested message = RequestOf(user);
        user.SecurityStamp = StampAfterAPasswordChange;
        _userManager.FindByIdAsync(user.Id.ToString()).Returns(user);
        _userManager.FindByEmailAsync(NewEmail).Returns(owner);
        StubSuccessfulSends();
        Error smtpError = new("Email.SendFailed", "SMTP relay refused the message.");
        _emailSender.SendAddressTakenNoticeAsync(owner.Id, NewEmail, Arg.Any<CancellationToken>())
            .Returns(Result.Failure(smtpError));
        EmailChangeRequestProcessor sut = CreateSut();

        Result result = await sut.ProcessAsync(message, CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(smtpError);
    }

    /// <summary>
    /// The JSON is what an older version stored. Such a message can wait for days in the dead-letter queue.
    /// </summary>
    [Fact]
    public async Task ProcessAsync_MessageWithoutADigest_SendsOnlyTheWarning()
    {
        ApplicationUser user = CreateUser();
        _userManager.FindByIdAsync(user.Id.ToString()).Returns(user);
        StubSuccessfulSends();
        EmailChangeRequestProcessor sut = CreateSut();
        string storedByAnOlderVersion =
            $$"""{"IdentityUserId":"{{user.Id}}","CurrentEmail":"{{CurrentEmail}}","NewEmail":"{{NewEmail}}"}""";
        object? message = sut.TryDeserialize(System.Text.Encoding.UTF8.GetBytes(storedByAnOlderVersion));

        Result result = await sut.ProcessAsync(message!, CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        await _emailSender.Received(1).SendChangeRequestedWarningAsync(
            user.Id, CurrentEmail, NewEmail, null, Arg.Any<CancellationToken>());
        await _emailSender.DidNotReceiveWithAnyArgs().SendVerificationAsync(default, default!, default!, default);
    }

    /// <summary>
    /// The warning lands in the requester's own inbox, so a difference here would tell them whether the new
    /// address has an account or is reserved (ADR-0059).
    /// </summary>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ProcessAsync_AnEarlierUndoStillWorks_WarnsWithItsEndWhateverTheTargetIs(
        bool taken, bool reserved)
    {
        ApplicationUser user = CreateUser();
        user.ArmEmailChangeRevert("frodo@bag-end.me", "FRODO@BAG-END.ME", ArmedAt);
        DateTimeOffset undoEndsAt = ArmedAt + _revertWindow.Lifespan;
        _clock.SetUtcNow(undoEndsAt.AddTicks(-1));
        _userManager.FindByIdAsync(user.Id.ToString()).Returns(user);
        _userManager.FindByEmailAsync(NewEmail).Returns(
            taken ? new ApplicationUser { Id = Guid.NewGuid(), UserName = "sam", Email = NewEmail } : null);
        _revertReservation.IsReservedAsync(NewEmail, user.Id, Arg.Any<CancellationToken>()).Returns(reserved);
        StubSuccessfulSends();
        EmailChangeRequestProcessor sut = CreateSut();

        Result result = await sut.ProcessAsync(RequestOf(user), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        await _emailSender.Received(1).SendChangeRequestedWarningAsync(
            user.Id, CurrentEmail, NewEmail, undoEndsAt, Arg.Any<CancellationToken>());
    }

    /// <summary>
    /// A warning of its own for the move back would let the reader of this inbox test which address the
    /// account came from.
    /// </summary>
    [Fact]
    public async Task ProcessAsync_MoveBackWhileTheEarlierUndoWorks_WarnsAsForAnyOtherTarget()
    {
        ApplicationUser user = CreateUser();
        user.ArmEmailChangeRevert(NewEmail, NewEmail.ToUpperInvariant(), ArmedAt);
        _userManager.FindByIdAsync(user.Id.ToString()).Returns(user);
        StubSuccessfulSends();
        EmailChangeRequestProcessor sut = CreateSut();

        await sut.ProcessAsync(RequestOf(user), CancellationToken.None);

        await _emailSender.Received(1).SendChangeRequestedWarningAsync(
            user.Id, CurrentEmail, NewEmail, ArmedAt + _revertWindow.Lifespan, Arg.Any<CancellationToken>());
    }

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(365 * TimeSpan.TicksPerDay)]
    public async Task ProcessAsync_TheEarlierUndoHasEnded_WarnsAsForAFirstChange(long ticksAfterTheEnd)
    {
        ApplicationUser user = CreateUser();
        user.ArmEmailChangeRevert("frodo@bag-end.me", "FRODO@BAG-END.ME", ArmedAt);
        _clock.SetUtcNow((ArmedAt + _revertWindow.Lifespan).AddTicks(ticksAfterTheEnd));
        _userManager.FindByIdAsync(user.Id.ToString()).Returns(user);
        StubSuccessfulSends();
        EmailChangeRequestProcessor sut = CreateSut();

        await sut.ProcessAsync(RequestOf(user), CancellationToken.None);

        await _emailSender.Received(1).SendChangeRequestedWarningAsync(
            user.Id, CurrentEmail, NewEmail, null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProcessAsync_TheEarlierUndoHasNoArmingTime_WarnsAsForAFirstChange()
    {
        // A row armed before #684. Nobody can date its undo, so it counts as ended everywhere.
        ApplicationUser user = CreateUser();
        user.EmailChangeRevertTo = "frodo@bag-end.me";
        _userManager.FindByIdAsync(user.Id.ToString()).Returns(user);
        StubSuccessfulSends();
        EmailChangeRequestProcessor sut = CreateSut();

        await sut.ProcessAsync(RequestOf(user), CancellationToken.None);

        await _emailSender.Received(1).SendChangeRequestedWarningAsync(
            user.Id, CurrentEmail, NewEmail, null, Arg.Any<CancellationToken>());
    }

    [Fact]
    public async Task ProcessAsync_VerificationSendFails_AsksForARetry()
    {
        ApplicationUser user = CreateUser();
        _userManager.FindByIdAsync(user.Id.ToString()).Returns(user);
        Error smtpError = new("Email.SendFailed", "SMTP relay refused the message.");
        _emailSender.SendChangeRequestedWarningAsync(user.Id, CurrentEmail, NewEmail, null, Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        _emailSender.SendVerificationAsync(user.Id, NewEmail, Arg.Any<string>(), Arg.Any<CancellationToken>())
            .Returns(Result.Failure(smtpError));
        EmailChangeRequestProcessor sut = CreateSut();

        Result result = await sut.ProcessAsync(RequestOf(user), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(smtpError);
    }

    [Fact]
    public async Task ProcessAsync_WarningSendFails_AsksForARetryAndSendsNoLink()
    {
        // The warning is the message this flow cannot afford to lose, so it goes first, and a failure on
        // it keeps the message on the queue before any link exists.
        ApplicationUser user = CreateUser();
        _userManager.FindByIdAsync(user.Id.ToString()).Returns(user);
        Error smtpError = new("Email.SendFailed", "SMTP relay refused the message.");
        _emailSender.SendChangeRequestedWarningAsync(
                user.Id, CurrentEmail, NewEmail, null, Arg.Any<CancellationToken>())
            .Returns(Result.Failure(smtpError));
        EmailChangeRequestProcessor sut = CreateSut();

        Result result = await sut.ProcessAsync(RequestOf(user), CancellationToken.None);

        result.IsFailure.ShouldBeTrue();
        result.Error.ShouldBe(smtpError);
        await _emailSender.DidNotReceiveWithAnyArgs().SendVerificationAsync(default, default!, default!, default);
    }

    [Theory]
    [InlineData("this is not json at all")]
    [InlineData("{}")]
    [InlineData("""{"IdentityUserId":"not-a-guid"}""")]
    [InlineData("""{"IdentityUserId":"0195f0f6-0000-7000-8000-000000000000","CurrentEmail":"","NewEmail":"a@b.pl"}""")]
    [InlineData("""{"IdentityUserId":"0195f0f6-0000-7000-8000-000000000000","CurrentEmail":"a@b.pl","NewEmail":"  "}""")]
    public void TryDeserialize_PoisonPayload_ReturnsTheNullVerdict(string poisonPayload)
    {
        EmailChangeRequestProcessor sut = CreateSut();

        object? message = sut.TryDeserialize(System.Text.Encoding.UTF8.GetBytes(poisonPayload));

        message.ShouldBeNull();
    }

    [Fact]
    public void TryDeserialize_ValidPayload_ReturnsTheTypedMessage()
    {
        Guid userId = Guid.CreateVersion7();
        EmailChangeRequestProcessor sut = CreateSut();

        object? message = sut.TryDeserialize(
            System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(
                new EmailChangeRequested(userId, CurrentEmail, NewEmail, "digest-at-the-request")));

        EmailChangeRequested typed = message.ShouldBeOfType<EmailChangeRequested>();
        typed.IdentityUserId.ShouldBe(userId);
        typed.CurrentEmail.ShouldBe(CurrentEmail);
        typed.NewEmail.ShouldBe(NewEmail);
        typed.SecurityStampDigest.ShouldBe("digest-at-the-request");
    }

    private static ApplicationUser CreateUser() =>
        new()
        {
            Id = Guid.NewGuid(),
            UserName = "frodo",
            Email = CurrentEmail,
            SecurityStamp = StampAtTheRequest
        };

    /// <summary>
    /// The message the request writes for the account as it is at the call.
    /// </summary>
    private static EmailChangeRequested RequestOf(ApplicationUser user) =>
        new(user.Id, CurrentEmail, NewEmail, SecurityStampDigest.Of(user.SecurityStamp!));

    private void StubSuccessfulSends()
    {
        _emailSender.SendChangeRequestedWarningAsync(default, default!, default!, default, default)
            .ReturnsForAnyArgs(Result.Success());
        _emailSender.SendAddressTakenNoticeAsync(default, default!, default).ReturnsForAnyArgs(Result.Success());
        _emailSender.SendVerificationAsync(default, default!, default!, default).ReturnsForAnyArgs(Result.Success());
    }

    private EmailChangeRequestProcessor CreateSut() =>
        new(
            _userManager,
            _emailSender,
            _revertReservation,
            _revertWindow,
            _clock,
            NullLogger<EmailChangeRequestProcessor>.Instance);

    private static UserManager<ApplicationUser> CreateUserManager() =>
        Substitute.For<UserManager<ApplicationUser>>(
            Substitute.For<IUserStore<ApplicationUser>>(),
            null!, null!, null!, null!, null!, null!, null!, null!);
}

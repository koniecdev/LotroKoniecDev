using System.Text;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Time.Testing;
using LotroKoniecDev.AuthSystem.API.Outbox;
using LotroKoniecDev.AuthSystem.API.Services.Accounts;
using LotroKoniecDev.AuthSystem.API.Services.Emails;
using LotroKoniecDev.AuthSystem.API.Tests.Unit.Shared;
using LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationUsers.Entities;
using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Constants;
using LotroKoniecDev.SharedKernel.Monads;
using NSubstitute;
using Shouldly;

namespace LotroKoniecDev.AuthSystem.API.Tests.Unit.Services.Emails;

/// <summary>
/// Everything that depends on the typed address happens here, where no stranger can see it (ADR-0093).
/// </summary>
public sealed class RegistrationRequestedProcessorTests
{
    private const string TypedEmail = "Frodo@Shire.me";

    private static readonly DateTimeOffset Now = new(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset DocumentsAcceptedAt = Now - TimeSpan.FromDays(3);

    private readonly UserManager<ApplicationUser> _userManager = CreateUserManager();
    private readonly IEmailChangeRevertReservation _revertReservation = Substitute.For<IEmailChangeRevertReservation>();
    private readonly IAccountConfirmationEmailSender _emailSender = Substitute.For<IAccountConfirmationEmailSender>();
    private readonly RegistrationLinkTokens _tokens =
        new(new EphemeralDataProtectionProvider(), new FakeTimeProvider(Now));
    private readonly CapturingLogger<RegistrationRequestedProcessor> _logger = new();

    /// <summary>
    /// The message waited for three days. Its link is still a fresh one, and the consents keep the time when
    /// they were given.
    /// </summary>
    [Fact]
    public async Task ProcessAsync_TheAddressIsFree_MailsALinkThatHoldsTheAddressAndTheTimeOfTheConsents()
    {
        string? token = null;
        _emailSender.SendRegistrationLinkAsync(
                TypedEmail, Arg.Do<string>(value => token = value), Arg.Any<CancellationToken>())
            .Returns(Result.Success());

        Result result = await CreateSut().ProcessAsync(Message(), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        _tokens.Read(token).ShouldBe(new RegistrationLink(TypedEmail, DocumentsAcceptedAt));
        LoggedEvent().ShouldBe((EventIds.RegistrationLinkSent, LogLevel.Information));
        _logger.Entries.ShouldAllBe(entry => !entry.Message.Contains(TypedEmail));
    }

    [Fact]
    public async Task ProcessAsync_AnAccountHasTheAddress_MailsItsOwnerTheNoticeAndNoLink()
    {
        ApplicationUser owner = new() { Id = Guid.CreateVersion7(), Email = "frodo@shire.me" };
        _userManager.FindByEmailAsync(TypedEmail).Returns(owner);
        _emailSender.SendRegistrationAttemptedNoticeAsync(owner.Id, owner.Email, Arg.Any<CancellationToken>())
            .Returns(Result.Success());

        Result result = await CreateSut().ProcessAsync(Message(), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        await _emailSender.Received(1)
            .SendRegistrationAttemptedNoticeAsync(owner.Id, owner.Email, Arg.Any<CancellationToken>());
        await _emailSender.DidNotReceiveWithAnyArgs().SendRegistrationLinkAsync(default!, default!, default);
        LoggedEvent().ShouldBe((EventIds.RegistrationAddressTaken, LogLevel.Information));
    }

    [Fact]
    public async Task ProcessAsync_TheAddressIsAnErasedAccountsMarker_SucceedsAndMailsNobody()
    {
        string marker = $"{AnonymizationConstants.EmailPrefix}{Guid.NewGuid():N}{AnonymizationConstants.EmailDomain}";
        ApplicationUser erased = new() { Id = Guid.CreateVersion7(), Email = marker, PasswordHash = null };
        _userManager.FindByEmailAsync(marker).Returns(erased);

        Result result = await CreateSut().ProcessAsync(
            new RegistrationRequested(marker, DocumentsAcceptedAt), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        await _emailSender.DidNotReceiveWithAnyArgs().SendRegistrationAttemptedNoticeAsync(default, default!, default);
        await _emailSender.DidNotReceiveWithAnyArgs().SendRegistrationLinkAsync(default!, default!, default);
        LoggedEvent().ShouldBe((EventIds.RegistrationAddressErased, LogLevel.Information));
    }

    [Fact]
    public async Task ProcessAsync_TheAddressIsReserved_SucceedsAndMailsNobody()
    {
        _revertReservation.IsReservedAsync(TypedEmail, null, Arg.Any<CancellationToken>()).Returns(true);

        Result result = await CreateSut().ProcessAsync(Message(), CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        await _emailSender.DidNotReceiveWithAnyArgs().SendRegistrationLinkAsync(default!, default!, default);
        await _emailSender.DidNotReceiveWithAnyArgs().SendRegistrationAttemptedNoticeAsync(default, default!, default);
        LoggedEvent().ShouldBe((EventIds.RegistrationAddressReserved, LogLevel.Information));
    }

    /// <summary>
    /// The consumer redelivers on a failure, so a failed send must come back as one and may not be logged as
    /// sent.
    /// </summary>
    [Fact]
    public async Task ProcessAsync_TheLinkCannotBeSent_ReturnsTheFailureAndLogsNoSend()
    {
        Error smtpDown = new("Email.SendFailed", "SMTP is down");
        _emailSender.SendRegistrationLinkAsync(default!, default!, default).ReturnsForAnyArgs(Result.Failure(smtpDown));

        Result result = await CreateSut().ProcessAsync(Message(), CancellationToken.None);

        result.Error.ShouldBe(smtpDown);
        _logger.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task ProcessAsync_TheNoticeCannotBeSent_ReturnsTheFailureAndLogsNoNotice()
    {
        Error smtpDown = new("Email.SendFailed", "SMTP is down");
        _userManager.FindByEmailAsync(TypedEmail)
            .Returns(new ApplicationUser { Id = Guid.CreateVersion7(), Email = "frodo@shire.me" });
        _emailSender.SendRegistrationAttemptedNoticeAsync(default, default!, default)
            .ReturnsForAnyArgs(Result.Failure(smtpDown));

        Result result = await CreateSut().ProcessAsync(Message(), CancellationToken.None);

        result.Error.ShouldBe(smtpDown);
        _logger.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task ProcessAsync_TheAppIsStopping_StopsBeforeAnyMail()
    {
        await Should.ThrowAsync<OperationCanceledException>(
            () => CreateSut().ProcessAsync(Message(), new CancellationToken(canceled: true)));

        await _emailSender.DidNotReceiveWithAnyArgs().SendRegistrationLinkAsync(default!, default!, default);
    }

    [Fact]
    public void TryDeserialize_AWholeMessage_ReturnsIt()
    {
        byte[] body = Encoding.UTF8.GetBytes(
            """{"Email":"Frodo@Shire.me","DocumentsAcceptedAt":"2026-12-30T12:00:00+00:00"}""");

        CreateSut().TryDeserialize(body).ShouldBe(Message());
    }

    /// <summary>
    /// <c>{}</c> is the row after the relay cut it. Published again by hand, it must park, never mail.
    /// </summary>
    [Theory]
    [InlineData("{}")]
    [InlineData("null")]
    [InlineData("this is not json at all")]
    [InlineData("""{"Email":"Frodo@Shire.me"}""")]
    [InlineData("""{"DocumentsAcceptedAt":"2026-12-30T12:00:00+00:00"}""")]
    [InlineData("""{"Email":"  ","DocumentsAcceptedAt":"2026-12-30T12:00:00+00:00"}""")]
    public void TryDeserialize_AMessageWithAPartMissing_ReturnsNothing(string body)
    {
        CreateSut().TryDeserialize(Encoding.UTF8.GetBytes(body)).ShouldBeNull();
    }

    private static RegistrationRequested Message() => new(TypedEmail, DocumentsAcceptedAt);

    private (int EventId, LogLevel Level) LoggedEvent()
    {
        CapturingLogger<RegistrationRequestedProcessor>.LogEntry entry = _logger.Entries.ShouldHaveSingleItem();
        return (entry.EventId, entry.Level);
    }

    private RegistrationRequestedProcessor CreateSut() =>
        new(_userManager, _revertReservation, _tokens, _emailSender, _logger);

    private static UserManager<ApplicationUser> CreateUserManager()
    {
        UserManager<ApplicationUser> userManager = Substitute.For<UserManager<ApplicationUser>>(
            Substitute.For<IUserStore<ApplicationUser>>(),
            null!, null!, null!, null!, null!, null!, null!, null!);
        userManager.FindByEmailAsync(Arg.Any<string>()).Returns((ApplicationUser?)null);
        return userManager;
    }
}

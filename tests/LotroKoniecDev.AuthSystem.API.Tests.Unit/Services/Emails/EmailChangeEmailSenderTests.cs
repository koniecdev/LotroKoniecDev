using Microsoft.Extensions.Logging.Abstractions;
using LotroKoniecDev.AuthSystem.API.Services.Emails;
using LotroKoniecDev.AuthSystem.API.Services.Emails.Templates;
using LotroKoniecDev.AuthSystem.API.Settings;
using LotroKoniecDev.AuthSystem.Infrastructure.Emails;
using LotroKoniecDev.AuthSystem.Persistence.Identity;
using LotroKoniecDev.SharedKernel.Monads;
using NSubstitute;
using Shouldly;

namespace LotroKoniecDev.AuthSystem.API.Tests.Unit.Services.Emails;

/// <summary>
/// Every integration test swaps this sender for a spy, so the Polish it writes is pinned only here.
/// </summary>
public sealed class EmailChangeEmailSenderTests
{
    private const string PreviousEmail = "bilbo@shire.me";
    private const string NewEmail = "frodo@shire.me";

    private readonly IEmailService _emailService = Substitute.For<IEmailService>();
    private readonly IEmailChangeVerificationLinkFactory _verificationLinkFactory =
        Substitute.For<IEmailChangeVerificationLinkFactory>();
    private readonly IEmailChangeRevertLinkFactory _revertLinkFactory = Substitute.For<IEmailChangeRevertLinkFactory>();

    [Theory]
    [InlineData(14 * 24, "Link działa przez 14 dni od wysłania tej wiadomości.")]
    [InlineData(24, "Link działa przez 24 godziny od wysłania tej wiadomości.")]
    [InlineData(1, "Link działa przez 1 godzinę od wysłania tej wiadomości.")]
    public async Task SendChangedNoticeWithRevert_NamesTheRevertWindowInTheFormThatFollowsPrzez(
        int revertWindowHours,
        string expected)
    {
        // "przez" needs other forms than the "wygasa po" the other e-mails use. With those, the undo
        // offer read "przez 14 dniach" (#1032).
        _revertLinkFactory.Create(Arg.Any<Guid>(), Arg.Any<string>(), Arg.Any<string>(), Arg.Any<string>())
            .Returns("https://auth.test/revert");
        EmailBody? captured = null;
        _emailService.SendAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Do<EmailBody>(body => captured = body),
                Arg.Any<CancellationToken>())
            .Returns(Result.Success());
        EmailChangeEmailSender sut = CreateSut();

        await sut.SendChangedNoticeWithRevertAsync(
            Guid.NewGuid(), PreviousEmail, NewEmail, "revert-token", TimeSpan.FromHours(revertWindowHours),
            CancellationToken.None);

        captured.ShouldNotBeNull();
        captured.PlainText.ShouldContain(expected);
        captured.Html.ShouldContain(expected);
    }

    [Fact]
    public async Task SendChangeRequestedWarning_NoUndoWorksNow_PromisesALinkToThisAddress()
    {
        Func<EmailBody?> sentBody = CaptureTheBody();
        EmailChangeEmailSender sut = CreateSut();

        await sut.SendChangeRequestedWarningAsync(
            Guid.NewGuid(), PreviousEmail, NewEmail, earlierUndoEndsAt: null, CancellationToken.None);

        EmailBody body = sentBody().ShouldNotBeNull();
        body.PlainText.ShouldContain(
            "Jeśli to nie Ty — natychmiast zmień hasło. Ktoś inny je zna. Gdy zmiana adresu jednak dojdzie do "
            + "skutku, wyślemy tu link, którym cofniesz ją i unieważnisz to hasło.");
        body.PlainText.ShouldNotContain("wcześniejszy adres konta");
        body.PlainText.ShouldNotContain("tamten adres");
        body.Html.ShouldContain("wyślemy tu link");
        body.Html.ShouldNotContain("wcześniejszy adres konta");
        body.Html.ShouldNotContain("tamten adres");
    }

    [Fact]
    public async Task SendChangeRequestedWarning_AnEarlierUndoStillWorks_PointsAtItsLinkAndNamesItsEnd()
    {
        DateTimeOffset undoEndsAt = new(2026, 12, 30, 13, 5, 0, TimeSpan.Zero);
        Func<EmailBody?> sentBody = CaptureTheBody();
        EmailChangeEmailSender sut = CreateSut();

        await sut.SendChangeRequestedWarningAsync(
            Guid.NewGuid(), PreviousEmail, NewEmail, undoEndsAt, CancellationToken.None);

        EmailBody body = sentBody().ShouldNotBeNull();
        body.PlainText.ShouldContain(
            "Jeśli to nie Ty — natychmiast zmień hasło. Ktoś inny je zna. Gdy zmiana adresu jednak dojdzie do "
            + "skutku, cofniesz ją linkiem, który wysłaliśmy już na wcześniejszy adres konta. Przywróci on konto "
            + "na tamten adres i unieważni to hasło. Link wygaśnie dnia 2026-12-30 o 14:05 czasu polskiego. "
            + "Do tego czasu nie wyślemy nowego. Wyjątek: gdy ta zmiana przenosi konto z powrotem na tamten "
            + "adres, link przestanie działać razem z nią i jej nie cofnie.");
        body.PlainText.ShouldNotContain("wyślemy tu link");

        // The renderer encodes "ó" in HTML, so the check takes the sentences without one.
        body.Html.ShouldContain(
            "Link wygaśnie dnia 2026-12-30 o 14:05 czasu polskiego. Do tego czasu nie wyślemy nowego. "
            + "Wyjątek: gdy ta zmiana przenosi konto z powrotem na tamten adres, link przestanie działać razem "
            + "z nią i jej nie cofnie.");
        body.Html.ShouldNotContain("wyślemy tu link");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SendChangedNotice_MentionsTheUndoLinkOnlyWhenThisChangeSentOne(bool undoLinkSent)
    {
        Func<EmailBody?> sentBody = CaptureTheBody();
        EmailChangeEmailSender sut = CreateSut();

        await sut.SendChangedNoticeAsync(
            Guid.NewGuid(), NewEmail, PreviousEmail, undoLinkSent, CancellationToken.None);

        EmailBody body = sentBody().ShouldNotBeNull();
        body.PlainText.Contains("skorzystaj z linku", StringComparison.Ordinal).ShouldBe(undoLinkSent);
        body.Html.Contains("skorzystaj z linku", StringComparison.Ordinal).ShouldBe(undoLinkSent);
    }

    private Func<EmailBody?> CaptureTheBody()
    {
        EmailBody? captured = null;
        _emailService.SendAsync(
                Arg.Any<string>(), Arg.Any<string>(), Arg.Do<EmailBody>(body => captured = body),
                Arg.Any<CancellationToken>())
            .Returns(Result.Success());

        return () => captured;
    }

    private EmailChangeEmailSender CreateSut() =>
        new(
            _emailService,
            _verificationLinkFactory,
            _revertLinkFactory,
            new EmailTemplateRenderer(
                Microsoft.Extensions.Options.Options.Create(new OpenIddictSettings
                {
                    Issuer = "https://auth.test"
                })),
            Microsoft.Extensions.Options.Options.Create(new EmailChangeTokenProviderOptions()),
            NullLogger<EmailChangeEmailSender>.Instance);
}

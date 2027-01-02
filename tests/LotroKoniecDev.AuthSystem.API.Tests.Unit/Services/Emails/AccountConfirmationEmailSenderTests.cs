using LotroKoniecDev.AuthSystem.API.Services.Emails;
using LotroKoniecDev.AuthSystem.API.Services.Emails.Templates;
using LotroKoniecDev.AuthSystem.API.Settings;
using LotroKoniecDev.AuthSystem.Infrastructure.Emails;
using LotroKoniecDev.SharedKernel.Monads;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Logging.Abstractions;
using NSubstitute;
using Shouldly;

namespace LotroKoniecDev.AuthSystem.API.Tests.Unit.Services.Emails;

/// <summary>
/// Every integration test swaps this sender for a spy, so the Polish it writes is pinned only here.
/// </summary>
public sealed class AccountConfirmationEmailSenderTests
{
    private const string Email = "frodo@shire.me";
    private const string Link = "https://auth.test/Account/CompleteRegistration?token=sealed";

    private readonly IEmailService _emailService = Substitute.For<IEmailService>();
    private readonly IRegistrationLinkFactory _registrationLinkFactory = Substitute.For<IRegistrationLinkFactory>();

    [Fact]
    public async Task SendRegistrationLink_TellsWhatTheLinkDoesAndHowLongItWorks()
    {
        _registrationLinkFactory.Create("sealed").Returns(Link);
        EmailBody? captured = null;
        string? subject = null;
        _emailService.SendAsync(
                Email, Arg.Do<string>(value => subject = value), Arg.Do<EmailBody>(body => captured = body),
                Arg.Any<CancellationToken>())
            .Returns(Result.Success());

        Result result = await CreateSut().SendRegistrationLinkAsync(Email, "sealed", CancellationToken.None);

        result.IsSuccess.ShouldBeTrue();
        subject.ShouldNotBeNull().ShouldStartWith("Dokończ rejestrację");
        EmailBody body = captured.ShouldNotBeNull();
        body.PlainText.ShouldContain(Link);
        body.Html.ShouldContain(Link);
        body.PlainText.ShouldContain("Link wygasa po 24 godzinach od wysłania tej wiadomości.");
        body.PlainText.ShouldContain("Konto nie istnieje i nie powstanie, dopóki ktoś nie dokończy rejestracji z tego linku.");
    }

    private AccountConfirmationEmailSender CreateSut() =>
        new(
            _emailService,
            Substitute.For<IEmailVerificationLinkFactory>(),
            _registrationLinkFactory,
            new EmailTemplateRenderer(
                Microsoft.Extensions.Options.Options.Create(new OpenIddictSettings
                {
                    Issuer = "https://auth.test"
                })),
            Microsoft.Extensions.Options.Options.Create(new DataProtectionTokenProviderOptions()),
            NullLogger<AccountConfirmationEmailSender>.Instance);
}

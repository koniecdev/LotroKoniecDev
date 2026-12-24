using FluentValidation.Results;
using LotroKoniecDev.AuthSystem.Infrastructure.Emails;

namespace LotroKoniecDev.AuthSystem.API.Tests.Unit.Settings;

public sealed class EmailOptionsValidatorTests
{
    private readonly EmailOptionsValidator _validator = new();

    [Fact]
    public void Validate_WithCompleteValidOptions_Passes()
    {
        EmailOptions options = Options();

        ValidationResult result = _validator.Validate(options);

        result.IsValid.ShouldBeTrue();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Validate_WithMissingSmtpHost_FailsNamingTheKey(string? host)
    {
        EmailOptions options = Options(host: host!);

        ValidationResult result = _validator.Validate(options);

        result.IsValid.ShouldBeFalse();
        result.Errors.ShouldContain(error => error.PropertyName == nameof(EmailOptions.Host));
        result.Errors.ShouldContain(error =>
            error.ErrorMessage.Contains("Email:Host", StringComparison.Ordinal));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a@b.c")]
    [InlineData("replies@example.com")]
    public void Validate_WithNoOrValidReplyTo_Passes(string? replyTo)
    {
        EmailOptions options = Options(replyTo: replyTo);

        ValidationResult result = _validator.Validate(options);

        result.IsValid.ShouldBeTrue();
    }

    [Theory]
    [InlineData("replies")]
    [InlineData("replies@example")]
    [InlineData("replies@")]
    [InlineData("Replies <replies@example.com>")]
    [InlineData("replies@example.com,other@example.com")]
    [InlineData(" replies@example.com")]
    public void Validate_WithMalformedReplyTo_FailsNamingTheSetting(string replyTo)
    {
        EmailOptions options = Options(replyTo: replyTo);

        ValidationResult result = _validator.Validate(options);

        result.IsValid.ShouldBeFalse();
        result.Errors.ShouldContain(error =>
            error.PropertyName == nameof(EmailOptions.ReplyTo)
            && error.ErrorMessage == "ReplyTo must be a valid email address");
    }

    [Theory]
    [InlineData(250, true)]
    [InlineData(251, false)]
    public void Validate_WithReplyToAroundTheMaximumLength_PassesOnlyUpToIt(int length, bool expected)
    {
        const string domain = "@example.com";
        EmailOptions options = Options(replyTo: new string('a', length - domain.Length) + domain);

        ValidationResult result = _validator.Validate(options);

        result.IsValid.ShouldBe(expected);
    }

    [Fact]
    public void Validate_WithReplyToShorterThanTheMinimumLength_FailsNamingTheMinimum()
    {
        EmailOptions options = Options(replyTo: "a@bc");

        ValidationResult result = _validator.Validate(options);

        result.Errors.ShouldContain(error =>
            error.PropertyName == nameof(EmailOptions.ReplyTo)
            && error.ErrorMessage == "ReplyTo must be at least 5 characters long");
    }

    private static EmailOptions Options(string host = "mailpit", string? replyTo = null) => new()
    {
        SenderEmail = "no-reply@lotro-translator.pl",
        Sender = "LotroKoniecDev",
        Host = host,
        Port = 587,
        Mode = EmailSecurityMode.StartTls,
        ReplyTo = replyTo
    };
}

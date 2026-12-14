using FluentValidation;

namespace LotroKoniecDev.Application.Features.UsageStatistics;

public sealed class SendUsageSessionCommandValidator : AbstractValidator<SendUsageSessionCommand>
{
    public SendUsageSessionCommandValidator()
    {
        RuleFor(command => command.Update).NotNull();

        When(command => command.Update is not null, () =>
        {
            RuleFor(command => command.Update.SessionId).NotEmpty();
            RuleFor(command => command.Update.InstallationId).NotEmpty();
            RuleFor(command => command.Update.AppVersion).NotEmpty();
            RuleFor(command => command.Update.Status).IsInEnum();
            RuleFor(command => command.Update.Errors).GreaterThanOrEqualTo(0);
            RuleFor(command => command.Update.Timestamp)
                .GreaterThanOrEqualTo(command => command.Update.StartedAt)
                .WithMessage("A session update cannot end before its session started.");
        });
    }
}

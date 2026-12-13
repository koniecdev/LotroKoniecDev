using System.Text;
using FluentValidation;

namespace LotroKoniecDev.Application.Features.ErrorReporting;

public sealed class SendErrorReportCommandValidator : AbstractValidator<SendErrorReportCommand>
{
    public SendErrorReportCommandValidator()
    {
        RuleFor(command => command.Payload).NotNull();

        When(command => command.Payload is not null, () =>
        {
            RuleFor(command => command.Payload.EventId).NotEmpty();
            RuleFor(command => command.Payload.EventJson).NotEmpty();
            RuleFor(command => command.Payload.LogText)
                .NotNull()
                .Must(text => text is null || Encoding.UTF8.GetByteCount(text) <= DesktopLogTail.MaxBytes)
                .WithMessage($"The log text of a report may hold at most {DesktopLogTail.MaxBytes} bytes.");
        });
    }
}

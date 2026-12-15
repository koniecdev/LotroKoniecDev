using FluentValidation;

namespace LotroKoniecDev.Application.Features.GameLaunching;

public sealed class StartLauncherCommandValidator : AbstractValidator<StartLauncherCommand>
{
    public StartLauncherCommandValidator()
    {
        RuleFor(x => x.GameFolder).NotEmpty();
    }
}

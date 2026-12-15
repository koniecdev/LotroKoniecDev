using FluentValidation;

namespace LotroKoniecDev.Application.Features.CleanStart;

public sealed class SettleCleanStartCommandValidator : AbstractValidator<SettleCleanStartCommand>
{
    public SettleCleanStartCommandValidator()
    {
        RuleFor(x => x.DatFilePath).NotEmpty();
        RuleFor(x => x.Files).NotNull();
    }
}

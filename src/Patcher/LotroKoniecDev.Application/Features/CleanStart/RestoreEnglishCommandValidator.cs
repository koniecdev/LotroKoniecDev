using FluentValidation;

namespace LotroKoniecDev.Application.Features.CleanStart;

public sealed class RestoreEnglishCommandValidator : AbstractValidator<RestoreEnglishCommand>
{
    public RestoreEnglishCommandValidator()
    {
        RuleFor(x => x.DatFilePath).NotEmpty();
        RuleFor(x => x.Files).NotNull();
    }
}

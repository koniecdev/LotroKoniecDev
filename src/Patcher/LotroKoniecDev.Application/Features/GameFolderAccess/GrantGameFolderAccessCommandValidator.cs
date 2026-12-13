using FluentValidation;

namespace LotroKoniecDev.Application.Features.GameFolderAccess;

public sealed class GrantGameFolderAccessCommandValidator : AbstractValidator<GrantGameFolderAccessCommand>
{
    public GrantGameFolderAccessCommandValidator()
    {
        RuleFor(x => x.DatFilePath).NotEmpty();
        RuleFor(x => x.ShownFolder).NotEmpty();
        RuleFor(x => x.Scope).IsInEnum();
    }
}

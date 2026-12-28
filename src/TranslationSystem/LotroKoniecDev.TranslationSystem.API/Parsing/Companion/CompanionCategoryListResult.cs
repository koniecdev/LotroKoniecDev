using System.Diagnostics.CodeAnalysis;

namespace LotroKoniecDev.TranslationSystem.API.Parsing.Companion;

/// <summary>
/// One category list, or the errors that refuse the whole upload, never both (spec 0008).
/// </summary>
internal sealed class CompanionCategoryListResult
{
    public CompanionCategoryList? List { get; }
    public IReadOnlyList<CompanionParseError> Errors { get; }

    [MemberNotNullWhen(false, nameof(List))]
    public bool IsRejected => List is null;

    public static CompanionCategoryListResult Read(CompanionCategoryList list) => new(list, []);

    public static CompanionCategoryListResult Rejected(IReadOnlyList<CompanionParseError> errors)
    {
        ArgumentOutOfRangeException.ThrowIfZero(errors.Count);

        return new CompanionCategoryListResult(null, errors);
    }

    private CompanionCategoryListResult(CompanionCategoryList? list, IReadOnlyList<CompanionParseError> errors)
    {
        List = list;
        Errors = errors;
    }
}

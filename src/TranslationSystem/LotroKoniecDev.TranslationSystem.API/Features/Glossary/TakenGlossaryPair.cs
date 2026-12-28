using System.Diagnostics.CodeAnalysis;
using LotroKoniecDev.TranslationSystem.Persistence.Consts;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LotroKoniecDev.TranslationSystem.API.Features.Glossary;

/// <summary>
/// Tells whether a save failed because another write took the same pair first (spec 0024).
/// </summary>
internal static class TakenGlossaryPair
{
    public static bool IsCauseOf(Exception exception, [NotNullWhen(true)] out PostgresException? refusal)
    {
        refusal = exception is DbUpdateException
        {
            InnerException: PostgresException
            {
                SqlState: PostgresErrorCodes.UniqueViolation,
                ConstraintName: GlossaryEntryIndexNames.OneEntryPerPair
            } postgresException
        }
            ? postgresException
            : null;

        return refusal is not null;
    }
}

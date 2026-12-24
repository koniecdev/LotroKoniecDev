using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Enums;

namespace LotroKoniecDev.TranslationSystem.API.Features.Translations;

/// <summary>The refusals of a save that does not name the text it replaces (#1589).</summary>
internal static class TranslatedTextPreconditionErrors
{
    public static readonly Error StaleText = new(
        "Translations.StaleText",
        "The Polish text of this row changed after it was read. Read the row again and send its new translatedTextETag in If-Match.",
        TypeOfError.PreconditionFailed);

    public static readonly Error TextTagRequired = new(
        "Translations.TextTagRequired",
        "Send the request again with the row's translatedTextETag in the If-Match header.",
        TypeOfError.PreconditionRequired);
}

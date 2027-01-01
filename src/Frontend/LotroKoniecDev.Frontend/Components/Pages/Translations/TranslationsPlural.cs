namespace LotroKoniecDev.Frontend.Components.Pages.Translations;

/// <summary>
/// The Polish word for a number of translations. The auth API has its own copy of this rule
/// (<c>AuthSystem.API.Common.PolishPlural</c>, #1032).
/// </summary>
internal static class TranslationsPlural
{
    public static string For(int count)
    {
        if (count == 1)
        {
            return "tłumaczenie";
        }

        int lastTwo = count % 100;
        int last = count % 10;
        return last is >= 2 and <= 4 && lastTwo is not (>= 12 and <= 14)
            ? "tłumaczenia"
            : "tłumaczeń";
    }
}

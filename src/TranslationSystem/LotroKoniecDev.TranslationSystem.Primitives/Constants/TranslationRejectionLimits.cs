namespace LotroKoniecDev.TranslationSystem.Primitives.Constants;

/// <summary>What the API and the website both check before a text is sent back (spec 0014).</summary>
public static class TranslationRejectionLimits
{
    /// <summary>The longest reason, in UTF-16 code units, counted after <c>TranslationRejectionReasonText.Clean</c>.</summary>
    public const int MaxReasonLength = 1000;
}

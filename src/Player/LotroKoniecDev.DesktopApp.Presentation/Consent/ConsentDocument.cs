namespace LotroKoniecDev.DesktopApp.Presentation.Consent;

/// <summary>
/// The shape of <c>consent.json</c>: what the player agreed to, to which text, and when (GDPR art. 7(1), spec 0021).
/// Every field is required, so a file with one missing reads as no answer.
/// </summary>
/// <param name="TextVersion">The version of the question's texts the answer was given to.</param>
internal sealed record ConsentDocument(
    int TextVersion,
    DateTimeOffset AskedAt,
    ConsentChoiceDocument CrashReports,
    ConsentChoiceDocument UsageStatistics);

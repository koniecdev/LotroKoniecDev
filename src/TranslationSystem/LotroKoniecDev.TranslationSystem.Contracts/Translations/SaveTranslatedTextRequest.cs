namespace LotroKoniecDev.TranslationSystem.Contracts.Translations;

/// <summary>
/// The row comes from the address and the translator from the authenticated identity, so the body carries
/// only the text (spec 0001, #1588).
/// </summary>
public sealed record SaveTranslatedTextRequest(string TranslatedText);

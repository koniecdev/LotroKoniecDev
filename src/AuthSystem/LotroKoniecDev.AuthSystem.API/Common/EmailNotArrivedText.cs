namespace LotroKoniecDev.AuthSystem.API.Common;

/// <summary>
/// Every page text that sends the reader to look for an e-mail we have sent carries this sentence (#1640).
/// The owner chose the wording. It names no Gmail tab, because the tab names depend on the Gmail language.
/// The website keeps its own copy in a class with the same name, so change both together.
/// </summary>
internal static class EmailNotArrivedText
{
    public const string Sentence =
        "Nic nie przyszło po kilku minutach? Sprawdź folder Spam, a w Gmailu także pozostałe zakładki skrzynki.";
}

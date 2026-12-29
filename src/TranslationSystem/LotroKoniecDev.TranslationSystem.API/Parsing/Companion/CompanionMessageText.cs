namespace LotroKoniecDev.TranslationSystem.API.Parsing.Companion;

/// <summary>
/// A message can repeat a value of the uploaded file, and that value can be as long as the file.
/// </summary>
internal static class CompanionMessageText
{
    public static string Shorten(string value, int maxLength)
    {
        if (value.Length <= maxLength)
        {
            return value;
        }

        // A cut between the two halves of one character would leave half of it in the message.
        int kept = char.IsHighSurrogate(value[maxLength - 1]) ? maxLength - 1 : maxLength;
        return $"{value[..kept]}…";
    }
}

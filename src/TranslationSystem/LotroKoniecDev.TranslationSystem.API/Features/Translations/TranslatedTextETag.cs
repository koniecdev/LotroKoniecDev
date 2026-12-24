using System.Security.Cryptography;
using System.Text;
using Microsoft.Net.Http.Headers;

namespace LotroKoniecDev.TranslationSystem.API.Features.Translations;

/// <summary>
/// The entity tag of the Polish a row shows (#1589). It is a hash of the text and of nothing else, so an
/// approval or an import, which keep the text, never make a translator's page out of date. A page sends it
/// back in <c>If-Match</c> with its save.
/// </summary>
internal static class TranslatedTextETag
{
    public const string RequestHeader = "If-Match";

    private const int HashBytes = 8;
    private const string OfNoText = "\"none\"";

    /// <summary>
    /// A quoted run of ASCII letters and digits, at most 64. The website sends no other shape, so another one
    /// would refuse every save (docs/API.md).
    /// </summary>
    public static string Of(string? shownText)
    {
        if (shownText is null)
        {
            return OfNoText;
        }

        byte[] hash = SHA256.HashData(Encoding.UTF8.GetBytes(shownText));
        return $"\"{Convert.ToHexStringLower(hash.AsSpan(0, HashBytes))}\"";
    }

    /// <summary>
    /// The tags of <c>If-Match</c>, empty when it is missing or cannot be read. <c>*</c> is left out: it names
    /// no text the caller saw.
    /// </summary>
    public static IReadOnlyList<EntityTagHeaderValue> SentIn(string? ifMatch) =>
        ifMatch is not null && EntityTagHeaderValue.TryParseList([ifMatch], out IList<EntityTagHeaderValue>? tags)
            ? [.. tags.Where(tag => !tag.Equals(EntityTagHeaderValue.Any))]
            : [];

    /// <summary>RFC 9110 §13.1.1 asks for the strong comparison, so a weak tag never matches.</summary>
    public static bool IsNamedBy(IReadOnlyList<EntityTagHeaderValue> seenTags, string? shownText)
    {
        EntityTagHeaderValue current = new(Of(shownText));
        return seenTags.Any(tag => tag.Compare(current, useStrongComparison: true));
    }
}

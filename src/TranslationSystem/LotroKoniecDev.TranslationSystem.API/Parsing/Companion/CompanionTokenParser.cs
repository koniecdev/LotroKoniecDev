using System.Diagnostics.CodeAnalysis;
using System.Globalization;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;

namespace LotroKoniecDev.TranslationSystem.API.Parsing.Companion;

/// <summary>
/// Reads <c>key:&lt;FileId&gt;:&lt;GossipId&gt;</c>, the form in which the LOTRO Companion files point at one
/// game text. A text is found only by these numbers, never by its words (spec 0008).
/// </summary>
internal static class CompanionTokenParser
{
    private const string Prefix = "key:";
    private const char NumberSeparator = ':';

    /// <summary>
    /// <see langword="true"/> also for a key that <see cref="TryParse"/> cannot read.
    /// </summary>
    public static bool LooksLikeToken(string value) => value.StartsWith(Prefix, StringComparison.Ordinal);

    public static bool TryParse(string value, [NotNullWhen(true)] out FragmentKey? key)
    {
        ArgumentNullException.ThrowIfNull(value);

        key = null;

        if (!LooksLikeToken(value))
        {
            return false;
        }

        ReadOnlySpan<char> numbers = value.AsSpan(Prefix.Length);
        int separatorPosition = numbers.IndexOf(NumberSeparator);
        if (separatorPosition < 0)
        {
            return false;
        }

        // NumberStyles.None: ASCII digits only, so no sign and no spaces.
        if (!int.TryParse(numbers[..separatorPosition], NumberStyles.None, CultureInfo.InvariantCulture, out int fileId)
            || !long.TryParse(numbers[(separatorPosition + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out long gossipId))
        {
            return false;
        }

        Result<FragmentKey> keyResult = FragmentKey.Create(fileId, gossipId);
        if (keyResult.IsFailure)
        {
            return false;
        }

        key = keyResult.Value;
        return true;
    }
}

using System.Globalization;
using System.Text;

namespace LotroKoniecDev.TranslationSystem.API.Parsing;

/// <summary>
/// Writes the <c>||</c> file (<c>file_id||gossip_id||content||args_order||args_id||approved||source_digest</c>)
/// byte for byte like the patcher's writer. Lines end with CRLF so the content hash is the same on
/// every platform. A golden fixture and a round trip through the other parser keep the two in step.
/// </summary>
/// <remarks>
/// No six-column mode: the patcher writes a row only when the fragment still holds the English that
/// <c>source_digest</c> describes (ADR-0047), so a file without it patches nothing. A row with older
/// approved texts is followed by <c>#older||file_id||gossip_id||digest[||digest…]</c>, which every
/// released patcher skips as a comment (ADR-0047, amendment of 2026-12-19).
/// </remarks>
internal sealed class TranslationFileSerializer : ITranslationFileSerializer
{
    private const string FieldSeparator = "||";
    private const string LineTerminator = "\r\n";
    private const string NullArgs = "NULL";
    private const string OlderDigestLinePrefix = "#older";

    public string Serialize(IReadOnlyList<ArtifactRow> rows)
    {
        ArgumentNullException.ThrowIfNull(rows);

        StringBuilder builder = new();

        foreach (ArtifactRow row in rows)
        {
            builder
                .Append(row.FileId.ToString(CultureInfo.InvariantCulture)).Append(FieldSeparator)
                .Append(row.GossipId.ToString(CultureInfo.InvariantCulture)).Append(FieldSeparator)
                .Append(TranslationLineEscaper.Escape(row.Content)).Append(FieldSeparator)
                .Append(row.ArgsOrder ?? NullArgs).Append(FieldSeparator)
                .Append(row.ArgsId ?? NullArgs).Append(FieldSeparator)
                .Append('1').Append(FieldSeparator)
                .Append(row.SourceDigest).Append(LineTerminator);

            if (row.OlderDigests.Count == 0)
            {
                continue;
            }

            builder
                .Append(OlderDigestLinePrefix).Append(FieldSeparator)
                .Append(row.FileId.ToString(CultureInfo.InvariantCulture)).Append(FieldSeparator)
                .Append(row.GossipId.ToString(CultureInfo.InvariantCulture));

            foreach (string olderDigest in row.OlderDigests)
            {
                builder.Append(FieldSeparator).Append(olderDigest);
            }

            builder.Append(LineTerminator);
        }

        return builder.ToString();
    }
}

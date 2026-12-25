using System.Globalization;
using System.Xml.Linq;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Services;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;

namespace LotroKoniecDev.TranslationSystem.API.Parsing.Companion;

/// <summary>
/// Turns one record of a LOTRO Companion file into a catalog entry. The texts keep the order of the file,
/// and a text inside an objective carries the number of that objective.
/// </summary>
internal sealed class CompanionRecordMapper
{
    private const string ObjectivePath = "objectives/objective";
    private const int MaxShownValueLength = 100;

    private readonly ICompanionRecordMap _recordMap;
    private readonly CompanionParseReport _report;

    /// <summary>
    /// <see langword="null"/> when the record is left out or has an error. The report says which.
    /// </summary>
    public CatalogEntry? Map(XElement record, int lineNumber)
    {
        ArgumentNullException.ThrowIfNull(record);

        if (ReadDid(record, lineNumber) is not { } did)
        {
            return null;
        }

        RecordPosition position = new(lineNumber, did.Value);

        int? level = ReadLevel(record, position);
        CatalogEntryCategory? category = ReadCategory(record, position);
        CatalogEntryName? name = ReadName(record, position);
        List<CatalogText> texts = ReadTexts(record, position);

        if (texts.Count is 0)
        {
            _report.CountLeftOutRecord("A record with no texts was left out.", did.Value);
            return null;
        }

        if (name is null)
        {
            _report.CountLeftOutRecord("A record with no name was left out.", did.Value);
            return null;
        }

        return CatalogEntry.Create(did, _recordMap.Kind, name, category, level, texts).Value;
    }

    public CompanionRecordMapper(ICompanionRecordMap recordMap, CompanionParseReport report)
    {
        _recordMap = recordMap;
        _report = report;
    }

    private CatalogEntryDid? ReadDid(XElement record, int lineNumber)
    {
        string value = ValueOf(record, "id");

        if (!int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int number))
        {
            _report.AddError(new CompanionParseError(lineNumber, null, $"The id at '@id' is not a number: '{Shorten(value)}'."));
            return null;
        }

        Result<CatalogEntryDid> didResult = CatalogEntryDid.Create(number);
        if (didResult.IsFailure)
        {
            _report.AddError(new CompanionParseError(lineNumber, null, $"{didResult.Error.Message} The value at '@id' is '{value}'."));
            return null;
        }

        return didResult.Value;
    }

    private int? ReadLevel(XElement record, RecordPosition position)
    {
        string value = ValueOf(record, "level");
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        // A sign is allowed, because -1 and -2 are codes of the game (spec 0008).
        if (int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int level))
        {
            return level;
        }

        AddError(position, $"The level at '@level' is not a number: '{Shorten(value)}'.");
        return null;
    }

    private CatalogEntryCategory? ReadCategory(XElement record, RecordPosition position)
    {
        Result<CatalogEntryCategory> categoryResult = CatalogEntryCategory.Create(ValueOf(record, "category"));
        if (categoryResult.IsSuccess)
        {
            return categoryResult.Value;
        }

        if (categoryResult.Error != DomainErrors.CatalogEntry.CategoryProperty.Blank)
        {
            AddError(position, categoryResult.Error.Message);
        }

        return null;
    }

    private CatalogEntryName? ReadName(XElement record, RecordPosition position)
    {
        Result<CatalogEntryName> nameResult = CatalogEntryName.Create(ValueOf(record, "name"));
        if (nameResult.IsSuccess)
        {
            return nameResult.Value;
        }

        if (nameResult.Error != DomainErrors.CatalogEntry.NameProperty.NullOrEmpty)
        {
            AddError(position, nameResult.Error.Message);
        }

        return null;
    }

    private List<CatalogText> ReadTexts(XElement record, RecordPosition position)
    {
        List<CatalogText> texts = [];
        int? objectiveIndex = null;

        foreach (XElement element in record.DescendantsAndSelf())
        {
            string path = PathOf(element);

            if (path is ObjectivePath)
            {
                objectiveIndex = ReadObjectiveIndex(element, position);
            }
            else if (!path.StartsWith($"{ObjectivePath}/", StringComparison.Ordinal))
            {
                objectiveIndex = null;
            }

            foreach (XAttribute attribute in element.Attributes())
            {
                string place = path.Length is 0 ? $"@{attribute.Name.LocalName}" : $"{path}/@{attribute.Name.LocalName}";
                CatalogTextRole? role = _recordMap.FindRole(place);

                if (CompanionTokenParser.TryParse(attribute.Value, out FragmentKey? key))
                {
                    if (role is not null)
                    {
                        texts.Add(new CatalogText(role, objectiveIndex, key));
                    }
                    else if (!_recordMap.IsLeftOutOnPurpose(place))
                    {
                        _report.CountTextInUnknownPlace(place, position.Did);
                    }
                }
                else if (role is not null)
                {
                    AddError(position, $"The text at '{place}' is not in the form key:<number>:<number>: '{Shorten(attribute.Value)}'.");
                }
            }
        }

        return texts;
    }

    private int? ReadObjectiveIndex(XElement objective, RecordPosition position)
    {
        string value = ValueOf(objective, "index");
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int index))
        {
            return index;
        }

        AddError(position, $"The objective number at '{ObjectivePath}/@index' is not a number: '{Shorten(value)}'.");
        return null;
    }

    private void AddError(RecordPosition position, string message) =>
        _report.AddError(new CompanionParseError(position.LineNumber, position.Did, message));

    private static string ValueOf(XElement element, string attributeName) =>
        element.Attribute(attributeName)?.Value ?? string.Empty;

    /// <summary>
    /// Empty for the record itself, which is loaded alone and so has no parent.
    /// </summary>
    private static string PathOf(XElement element) =>
        string.Join('/', element
            .AncestorsAndSelf()
            .TakeWhile(ancestor => ancestor.Parent is not null)
            .Reverse()
            .Select(ancestor => ancestor.Name.LocalName));

    private static string Shorten(string value) =>
        value.Length <= MaxShownValueLength ? value : $"{value[..MaxShownValueLength]}…";

    private readonly record struct RecordPosition(int LineNumber, int Did);
}

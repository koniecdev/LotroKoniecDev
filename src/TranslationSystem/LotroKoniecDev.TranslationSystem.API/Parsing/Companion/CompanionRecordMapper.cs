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

    /// <summary>
    /// No path in a real file comes near it. It keeps a broken file with thousands of nested elements from
    /// costing much time, and it bounds the length of a message that names a place.
    /// </summary>
    internal const int MaxPathLength = 200;

    private readonly ICompanionRecordMap _recordMap;
    private readonly CompanionParseReport _report;

    /// <summary>
    /// <see langword="null"/> when the record is left out or its id cannot be used. Any other error is only in
    /// the report, and then the entry is not complete: the report refuses the whole file.
    /// </summary>
    public CatalogEntry? Map(XElement record, int lineNumber)
    {
        if (ReadDid(record, lineNumber) is not { } did)
        {
            return null;
        }

        RecordPosition position = new(lineNumber, did.Value);

        int? level = ReadLevel(record, position);
        CatalogEntryCategory? category = ReadCategory(record, position);
        CatalogEntryName? name = ReadName(record, position);
        List<CatalogText> texts = [];
        ReadTexts(record, string.Empty, null, position, texts);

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

        // Text that is not a number leaves 0 here, and 0 is outside the range of a DID.
        _ = int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int number);

        Result<CatalogEntryDid> didResult = CatalogEntryDid.Create(number);
        if (didResult.IsSuccess)
        {
            return didResult.Value;
        }

        _report.AddError(new CompanionParseError(
            lineNumber, null, $"{didResult.Error.Message} The value at '@id' is '{Shorten(value)}'."));
        return null;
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

        AddError(position, $"The level at '@level' is not a whole number from {int.MinValue} to {int.MaxValue}: '{Shorten(value)}'.");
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

    /// <summary>
    /// Goes down the record in the order of the file. <paramref name="path"/> is empty for the record itself.
    /// </summary>
    private void ReadTexts(
        XElement element,
        string path,
        int? objectiveIndex,
        RecordPosition position,
        List<CatalogText> texts)
    {
        if (path.Length > MaxPathLength)
        {
            AddError(position, $"The path of an element is longer than {MaxPathLength} characters: '{Shorten(path)}'.");
            return;
        }

        if (path is ObjectivePath)
        {
            objectiveIndex = ReadObjectiveIndex(element, position);
        }

        foreach (XAttribute attribute in element.Attributes())
        {
            ReadText(attribute.Value, Join(path, $"@{attribute.Name.LocalName}"), objectiveIndex, position, texts);
        }

        foreach (XElement child in element.Elements())
        {
            ReadTexts(child, Join(path, child.Name.LocalName), objectiveIndex, position, texts);
        }
    }

    private void ReadText(
        string value,
        string place,
        int? objectiveIndex,
        RecordPosition position,
        List<CatalogText> texts)
    {
        CatalogTextRole? role = _recordMap.FindRole(place);

        if (CompanionTokenParser.TryParse(value, out FragmentKey? key))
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
            AddError(position, $"The text at '{place}' is not in the form key:<number>:<number>: '{Shorten(value)}'.");
        }
    }

    private int? ReadObjectiveIndex(XElement objective, RecordPosition position)
    {
        string value = ValueOf(objective, "index");
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int index))
        {
            return index;
        }

        AddError(position, $"The objective number at '{ObjectivePath}/@index' is not a whole number from 0 to {int.MaxValue}: '{Shorten(value)}'.");
        return null;
    }

    private void AddError(RecordPosition position, string message) =>
        _report.AddError(new CompanionParseError(position.LineNumber, position.Did, message));

    private static string ValueOf(XElement element, string attributeName) =>
        element.Attribute(attributeName)?.Value ?? string.Empty;

    private static string Join(string path, string name) => path.Length is 0 ? name : $"{path}/{name}";

    private static string Shorten(string value)
    {
        if (value.Length <= MaxShownValueLength)
        {
            return value;
        }

        // A cut between the two halves of one character would leave half of it in the message.
        int kept = char.IsHighSurrogate(value[MaxShownValueLength - 1]) ? MaxShownValueLength - 1 : MaxShownValueLength;
        return $"{value[..kept]}…";
    }

    private readonly record struct RecordPosition(int LineNumber, int Did);
}

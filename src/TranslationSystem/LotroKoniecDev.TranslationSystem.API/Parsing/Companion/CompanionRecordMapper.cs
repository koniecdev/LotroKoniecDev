using System.Globalization;
using System.Xml;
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
    /// The longest path in the real files has 75 characters. Each place below an element holds a copy of its
    /// path, so a broken file with thousands of nested elements, or with a very long name, must stop early.
    /// </summary>
    internal const int MaxPathLength = 200;

    /// <summary>
    /// The largest real record has 163 texts. One entry is saved whole and shown whole, so a record with a million
    /// texts, which fits into a very small zip, would take the memory of the server.
    /// </summary>
    internal const int MaxTexts = 1_000;

    private readonly ICompanionRecordMap _recordMap;
    private readonly CompanionCategoryList? _categoryList;
    private readonly CompanionParseReport _report;

    /// <summary>
    /// <see langword="null"/> when the record is left out or its id cannot be used. Any other error is only in
    /// the report, and then the entry is not complete: the report refuses the whole file.
    /// </summary>
    /// <param name="reader">Reads only this record. An error can leave it before the end of the record.</param>
    public async Task<CatalogEntry?> MapAsync(XmlReader reader, int lineNumber, CancellationToken cancellationToken)
    {
        // The first read goes to the element of the record.
        await reader.ReadAsync();

        if (ReadDid(reader, lineNumber) is not { } did)
        {
            return null;
        }

        RecordPosition position = new(lineNumber, did.Value);

        int? level = ReadLevel(reader, position);
        CatalogEntryCategory? categoryNumber = ReadCategoryNumber(reader, position);
        CatalogEntryCategory? categoryName = categoryNumber is null ? null : _categoryList?.Find(categoryNumber.Value);
        CatalogEntryName? name = ReadName(reader, position);
        List<CatalogText> texts = await ReadTextsAsync(reader, position, cancellationToken);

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

        if (_categoryList is not null && categoryNumber is not null && categoryName is null)
        {
            _report.CountCategoryWithoutName(did.Value);
        }

        return CatalogEntry.Create(did, _recordMap.Kind, name, categoryName ?? categoryNumber, level, texts).Value;
    }

    public CompanionRecordMapper(
        ICompanionRecordMap recordMap,
        CompanionCategoryList? categoryList,
        CompanionParseReport report)
    {
        _recordMap = recordMap;
        _categoryList = categoryList;
        _report = report;
    }

    private CatalogEntryDid? ReadDid(XmlReader reader, int lineNumber)
    {
        string value = ValueOf(reader, "id");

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

    private int? ReadLevel(XmlReader reader, RecordPosition position)
    {
        string value = ValueOf(reader, "level");
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        // A sign is allowed, because -1 and -2 are codes of the game (spec 0008).
        if (int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int level))
        {
            return level;
        }

        // The minus sign of the limit depends on the language of the machine (ADR-0044 §1).
        AddError(position, string.Create(
            CultureInfo.InvariantCulture,
            $"The level at '@level' is not a whole number from {int.MinValue} to {int.MaxValue}: '{Shorten(value)}'."));
        return null;
    }

    private CatalogEntryCategory? ReadCategoryNumber(XmlReader reader, RecordPosition position)
    {
        Result<CatalogEntryCategory> categoryResult = CatalogEntryCategory.Create(ValueOf(reader, "category"));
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

    private CatalogEntryName? ReadName(XmlReader reader, RecordPosition position)
    {
        Result<CatalogEntryName> nameResult = CatalogEntryName.Create(ValueOf(reader, "name"));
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

    private async Task<List<CatalogText>> ReadTextsAsync(
        XmlReader reader,
        RecordPosition position,
        CancellationToken cancellationToken)
    {
        List<CatalogText> texts = [];
        int? objectiveIndex = null;

        // The path of each open element, from the record down. The path of the record itself is empty.
        List<string> openPaths = [];

        do
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (reader.NodeType is not XmlNodeType.Element)
            {
                continue;
            }

            // The elements on this level and below it are closed.
            openPaths.RemoveRange(reader.Depth, openPaths.Count - reader.Depth);

            string path = openPaths.Count is 0 ? string.Empty : Join(openPaths[^1], reader.LocalName);
            if (path.Length > MaxPathLength)
            {
                AddError(position, $"The path of an element is longer than {MaxPathLength} characters: '{Shorten(path)}'.");
                break;
            }

            openPaths.Add(path);

            if (path is ObjectivePath)
            {
                objectiveIndex = ReadObjectiveIndex(reader, position);
            }
            else if (!path.StartsWith($"{ObjectivePath}/", StringComparison.Ordinal))
            {
                objectiveIndex = null;
            }

            while (reader.MoveToNextAttribute())
            {
                ReadText(reader.Value, Join(path, $"@{reader.LocalName}"), objectiveIndex, position, texts);
            }

            if (texts.Count > MaxTexts)
            {
                AddError(position, $"The record has more than {MaxTexts} texts.");
                break;
            }
        }
        while (await reader.ReadAsync());

        return texts;
    }

    private void ReadText(
        string value,
        string place,
        int? objectiveIndex,
        RecordPosition position,
        List<CatalogText> texts)
    {
        // Companion can write an empty value for a text that the game left empty.
        if (string.IsNullOrWhiteSpace(value))
        {
            return;
        }

        if (_recordMap.FindRole(place) is not { } role)
        {
            if (CompanionTokenParser.LooksLikeToken(value) && !_recordMap.IsLeftOutOnPurpose(place))
            {
                _report.CountTextInUnknownPlace(Shorten(place), position.Did);
            }

            return;
        }

        if (CompanionTokenParser.TryParse(value, out FragmentKey? key))
        {
            texts.Add(new CatalogText(role, objectiveIndex, key));
            return;
        }

        AddError(position, $"The text at '{place}' is not key:<number>:<number>, or a number is out of range: '{Shorten(value)}'.");
    }

    private int? ReadObjectiveIndex(XmlReader reader, RecordPosition position)
    {
        string value = ValueOf(reader, "index");
        if (int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int index))
        {
            return index;
        }

        AddError(position, $"The objective number at '{ObjectivePath}/@index' is not a whole number from 0 to {int.MaxValue}: '{Shorten(value)}'.");
        return null;
    }

    private void AddError(RecordPosition position, string message) =>
        _report.AddError(new CompanionParseError(position.LineNumber, position.Did, message));

    private static string ValueOf(XmlReader reader, string attributeName) =>
        reader.GetAttribute(attributeName) ?? string.Empty;

    private static string Join(string path, string name) => path.Length is 0 ? name : $"{path}/{name}";

    private static string Shorten(string value) => CompanionMessageText.Shorten(value, MaxShownValueLength);

    private readonly record struct RecordPosition(int LineNumber, int Did);
}

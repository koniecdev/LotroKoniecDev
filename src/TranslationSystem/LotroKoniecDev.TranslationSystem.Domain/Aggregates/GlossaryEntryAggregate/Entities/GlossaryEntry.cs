using System.Diagnostics.CodeAnalysis;
using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Core.Errors;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;

namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.Entities;

/// <summary>
/// One agreed translation of one English term (spec 0024, ADR-0090). Every write makes its own row of the
/// history, so no caller can forget it. A removed entry stays in the table, because its history names it.
/// </summary>
public sealed class GlossaryEntry : AggregateRoot<GlossaryEntryId>
{
    private readonly List<GlossaryChange> _newChanges = [];

    public GlossaryEnglishTerm EnglishTerm { get; private set; }
    public GlossaryPolishTerm PolishTerm { get; private set; }
    public GlossaryNote? Note { get; private set; }
    public GlossaryOtherPolishForms OtherPolishForms { get; private set; }
    public bool WarnsWhenMissing { get; private set; }

    /// <summary>
    /// What an English text must hold for this entry to match (<see cref="GlossaryTermText.LiteralOf"/>).
    /// Stored, so the database can look for it, and so two entries with the same term are easy to find.
    /// </summary>
    public string MatchText { get; private set; }

    public bool IsRemoved { get; private set; }

    /// <summary>
    /// One higher on every write. A form sends back the one it saw.
    /// </summary>
    public int Version { get; private set; }

    /// <summary>
    /// Only the changes made on this object, for the save. A load never fills the list, so it is not the
    /// history, and no rule may read it as one (ADR-0079 §5).
    /// </summary>
    public IReadOnlyList<GlossaryChange> NewChanges => _newChanges;

    /// <summary>
    /// The same text again is a success that writes nothing, and it is checked before
    /// <paramref name="seenVersion"/>, because the website sends a PUT again when it gets no answer.
    /// </summary>
    public Result Change(GlossaryEntryText text, TranslatorId changedBy, int seenVersion, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(text);

        if (IsRemoved)
        {
            return Result.Failure(DomainErrors.GlossaryEntry.NotFound(Id));
        }

        GlossaryEntryText before = CurrentText();
        if (before == text)
        {
            return Result.Success();
        }

        if (Version != seenVersion)
        {
            return Result.Failure(DomainErrors.GlossaryEntry.ChangedMeanwhile);
        }

        SetText(text);
        Record(GlossaryChange.OfAChange(Id, before, text, changedBy, now));

        return Result.Success();
    }

    /// <summary>
    /// Removing a removed entry changes nothing.
    /// </summary>
    public void Remove(TranslatorId removedBy, DateTimeOffset now)
    {
        if (IsRemoved)
        {
            return;
        }

        IsRemoved = true;
        Record(GlossaryChange.OfARemoval(Id, CurrentText(), removedBy, now));
    }

    public static GlossaryEntry Create(GlossaryEntryText text, TranslatorId createdBy, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(text);

        GlossaryEntryId id = GlossaryEntryId.Create();

        return new GlossaryEntry(id, text, GlossaryChange.OfACreation(id, text, createdBy, now));
    }

    private GlossaryEntry(GlossaryEntryId id, GlossaryEntryText text, GlossaryChange creation) : base(id)
    {
        SetText(text);
        Record(creation);
    }

    private GlossaryEntry()
    {
        EnglishTerm = null!;
        PolishTerm = null!;
        OtherPolishForms = null!;
        MatchText = null!;
    }

    private GlossaryEntryText CurrentText() => new(EnglishTerm, PolishTerm, Note, OtherPolishForms, WarnsWhenMissing);

    [MemberNotNull(nameof(EnglishTerm), nameof(PolishTerm), nameof(OtherPolishForms), nameof(MatchText))]
    private void SetText(GlossaryEntryText text)
    {
        EnglishTerm = text.EnglishTerm;
        PolishTerm = text.PolishTerm;
        Note = text.Note;
        OtherPolishForms = text.OtherPolishForms;
        WarnsWhenMissing = text.WarnsWhenMissing;
        MatchText = GlossaryTermText.LiteralOf(text.EnglishTerm.Value);
    }

    private void Record(GlossaryChange change)
    {
        _newChanges.Add(change);
        Version++;
    }
}

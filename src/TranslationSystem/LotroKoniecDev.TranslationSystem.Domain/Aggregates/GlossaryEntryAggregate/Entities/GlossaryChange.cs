using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Guards;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;

namespace LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.Entities;

/// <summary>
/// One row of the glossary's history: who changed an entry, when, and its text before and after (spec 0024).
/// Only <see cref="GlossaryEntry"/> creates one, and nothing changes or deletes it.
/// </summary>
public sealed class GlossaryChange : Entity<GlossaryChangeId>
{
    /// <summary>
    /// No foreign key in the database, because the entry already points at its latest change (ADR-0090).
    /// </summary>
    public GlossaryEntryId EntryId { get; }

    public GlossaryChangeKind Kind { get; }
    public TranslatorId AuthorId { get; }
    public DateTimeOffset ChangedAt { get; }

    /// <summary>Null for a new entry.</summary>
    public GlossaryEntryText? Before { get; }

    /// <summary>Null for a removed entry.</summary>
    public GlossaryEntryText? After { get; }

    internal static GlossaryChange OfACreation(
        GlossaryEntryId entryId, GlossaryEntryText after, TranslatorId authorId, DateTimeOffset now) =>
        Create(entryId, GlossaryChangeKind.Created, before: null, after, authorId, now);

    internal static GlossaryChange OfAChange(
        GlossaryEntryId entryId,
        GlossaryEntryText before,
        GlossaryEntryText after,
        TranslatorId authorId,
        DateTimeOffset now) =>
        Create(entryId, GlossaryChangeKind.Changed, before, after, authorId, now);

    internal static GlossaryChange OfARemoval(
        GlossaryEntryId entryId, GlossaryEntryText before, TranslatorId authorId, DateTimeOffset now) =>
        Create(entryId, GlossaryChangeKind.Removed, before, after: null, authorId, now);

    private GlossaryChange(
        GlossaryChangeId id,
        GlossaryEntryId entryId,
        GlossaryChangeKind kind,
        TranslatorId authorId,
        DateTimeOffset changedAt,
        GlossaryEntryText? before,
        GlossaryEntryText? after) : base(id)
    {
        EntryId = entryId;
        Kind = kind;
        AuthorId = authorId;
        ChangedAt = changedAt;
        Before = before;
        After = after;
    }

    private GlossaryChange()
    {
    }

    private static GlossaryChange Create(
        GlossaryEntryId entryId,
        GlossaryChangeKind kind,
        GlossaryEntryText? before,
        GlossaryEntryText? after,
        TranslatorId authorId,
        DateTimeOffset now)
    {
        Ensure.NotEmpty(entryId);
        Ensure.NotEmpty(authorId);
        Ensure.NotEmpty(now);

        return new GlossaryChange(GlossaryChangeId.Create(), entryId, kind, authorId, now, before, after);
    }
}

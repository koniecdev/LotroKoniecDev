using LotroKoniecDev.SharedKernel.Enums;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;

namespace LotroKoniecDev.TranslationSystem.Domain.Tests.Unit.Tests.Aggregates.GlossaryEntryAggregate;

public sealed class GlossaryEntryTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
    private static readonly TranslatorId Author = TranslatorId.Create();
    private static readonly TranslatorId SomeoneElse = TranslatorId.Create();
    private static readonly GlossaryEntryText First = Text("… Shirriff", "Szeryf");
    private static readonly GlossaryEntryText Second = Text("Shirriffs", "Szeryfowie");

    [Fact]
    public void Create_ShouldHoldTheTextAndItsFirstChange()
    {
        // Act
        GlossaryEntry entry = GlossaryEntry.Create(First, Author, Now);

        // Assert
        entry.EnglishTerm.ShouldBe(First.EnglishTerm);
        entry.PolishTerm.ShouldBe(First.PolishTerm);
        entry.Note.ShouldBe(First.Note);
        entry.OtherPolishForms.ShouldBe(First.OtherPolishForms);
        entry.WarnsWhenMissing.ShouldBeTrue();
        entry.MatchText.ShouldBe("shirriff");
        entry.IsRemoved.ShouldBeFalse();
        ShouldBeTheLatestChangeOf(entry, GlossaryChangeKind.Created, before: null, after: First, Author, Now);
    }

    [Fact]
    public void Change_WithTheLatestChangeId_ShouldTakeTheTextAndRecordBothTexts()
    {
        // Arrange
        GlossaryEntry entry = GlossaryEntry.Create(First, Author, Now);
        GlossaryChangeId seen = entry.LatestChangeId;

        // Act
        Result result = entry.Change(Second, SomeoneElse, seen, Now.AddHours(1));

        // Assert
        result.IsSuccess.ShouldBeTrue();
        entry.EnglishTerm.ShouldBe(Second.EnglishTerm);
        entry.PolishTerm.ShouldBe(Second.PolishTerm);
        entry.MatchText.ShouldBe("shirriffs");
        entry.LatestChangeId.ShouldNotBe(seen);
        ShouldBeTheLatestChangeOf(entry, GlossaryChangeKind.Changed, First, Second, SomeoneElse, Now.AddHours(1));
    }

    [Fact]
    public void Change_WithAnOlderChangeId_ShouldBeRefusedAndChangeNothing()
    {
        // Arrange
        GlossaryEntry entry = GlossaryEntry.Create(First, Author, Now);
        GlossaryChangeId seen = entry.LatestChangeId;
        entry.Change(Second, SomeoneElse, seen, Now.AddHours(1));
        GlossaryChange latest = entry.LatestChange;

        // Act
        Result result = entry.Change(Text("Shirriff", "Stróż"), Author, seen, Now.AddHours(2));

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("GlossaryEntry.ChangedMeanwhile");
        result.Error.Type.ShouldBe(TypeOfError.Conflict);
        entry.PolishTerm.ShouldBe(Second.PolishTerm);
        entry.LatestChange.ShouldBeSameAs(latest);
    }

    [Fact]
    public void Change_ToTheTextItHas_ShouldSucceedAndRecordNothingEvenWithAnOlderChangeId()
    {
        // Arrange: the website sends the same PUT again when the first answer got lost.
        GlossaryEntry entry = GlossaryEntry.Create(First, Author, Now);
        GlossaryChangeId seen = entry.LatestChangeId;
        entry.Change(Second, Author, seen, Now.AddHours(1));
        GlossaryChange latest = entry.LatestChange;

        // Act
        Result result = entry.Change(Second, Author, seen, Now.AddHours(2));

        // Assert
        result.IsSuccess.ShouldBeTrue();
        entry.LatestChange.ShouldBeSameAs(latest);
    }

    [Fact]
    public void Remove_ShouldMarkItAndRecordTheTextItHad()
    {
        // Arrange
        GlossaryEntry entry = GlossaryEntry.Create(First, Author, Now);

        // Act
        entry.Remove(SomeoneElse, Now.AddHours(1));

        // Assert
        entry.IsRemoved.ShouldBeTrue();
        ShouldBeTheLatestChangeOf(entry, GlossaryChangeKind.Removed, First, after: null, SomeoneElse, Now.AddHours(1));
    }

    [Fact]
    public void Remove_ARemovedEntry_ShouldRecordNothing()
    {
        // Arrange
        GlossaryEntry entry = GlossaryEntry.Create(First, Author, Now);
        entry.Remove(Author, Now.AddHours(1));
        GlossaryChange latest = entry.LatestChange;

        // Act
        entry.Remove(SomeoneElse, Now.AddHours(2));

        // Assert
        entry.LatestChange.ShouldBeSameAs(latest);
    }

    [Fact]
    public void Change_ARemovedEntry_ShouldBeNotFoundEvenWithTheSameText()
    {
        // Arrange
        GlossaryEntry entry = GlossaryEntry.Create(First, Author, Now);
        entry.Remove(Author, Now.AddHours(1));

        // Act
        Result result = entry.Change(First, Author, entry.LatestChangeId, Now.AddHours(2));

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("GlossaryEntry.NotFound");
        result.Error.Type.ShouldBe(TypeOfError.NotFound);
    }

    [Fact]
    public void Create_WithoutAnAuthor_ShouldThrow()
    {
        // Assert: a history row always names a person.
        Should.Throw<ArgumentException>(() => GlossaryEntry.Create(First, TranslatorId.Empty, Now));
    }

    [Fact]
    public void Create_WithoutATime_ShouldThrow()
    {
        // Assert: a history row always says when.
        Should.Throw<ArgumentException>(() => GlossaryEntry.Create(First, Author, default));
    }

    private static void ShouldBeTheLatestChangeOf(
        GlossaryEntry entry,
        GlossaryChangeKind kind,
        GlossaryEntryText? before,
        GlossaryEntryText? after,
        TranslatorId author,
        DateTimeOffset changedAt)
    {
        entry.LatestChange.Id.ShouldBe(entry.LatestChangeId);
        entry.LatestChange.EntryId.ShouldBe(entry.Id);
        entry.LatestChange.Kind.ShouldBe(kind);
        entry.LatestChange.Before.ShouldBe(before);
        entry.LatestChange.After.ShouldBe(after);
        entry.LatestChange.AuthorId.ShouldBe(author);
        entry.LatestChange.ChangedAt.ShouldBe(changedAt);
    }

    private static GlossaryEntryText Text(string englishTerm, string polishTerm) =>
        GlossaryEntryText.Create(englishTerm, polishTerm, "strażnik porządku", ["Szeryfka"], warnsWhenMissing: true).Value;
}

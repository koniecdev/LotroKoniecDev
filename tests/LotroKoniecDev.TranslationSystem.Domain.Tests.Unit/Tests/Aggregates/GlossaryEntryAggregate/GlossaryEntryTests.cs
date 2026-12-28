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
        entry.Version.ShouldBe(1);
        entry.NewChanges.Count.ShouldBe(1);
        GlossaryChange change = entry.NewChanges[^1];
        change.Id.ShouldNotBe(GlossaryChangeId.Empty);
        change.EntryId.ShouldBe(entry.Id);
        change.Kind.ShouldBe(GlossaryChangeKind.Created);
        change.Before.ShouldBeNull();
        change.After.ShouldBe(First);
        change.AuthorId.ShouldBe(Author);
        change.ChangedAt.ShouldBe(Now);
    }

    [Fact]
    public void Change_WithTheCurrentVersion_ShouldTakeTheTextAndRecordBothTexts()
    {
        // Arrange
        GlossaryEntry entry = GlossaryEntry.Create(First, Author, Now);

        // Act
        Result result = entry.Change(Second, SomeoneElse, seenVersion: 1, Now.AddHours(1));

        // Assert
        result.IsSuccess.ShouldBeTrue();
        entry.EnglishTerm.ShouldBe(Second.EnglishTerm);
        entry.PolishTerm.ShouldBe(Second.PolishTerm);
        entry.MatchText.ShouldBe("shirriffs");
        entry.Version.ShouldBe(2);
        entry.NewChanges.Count.ShouldBe(2);
        GlossaryChange change = entry.NewChanges[^1];
        change.Id.ShouldNotBe(GlossaryChangeId.Empty);
        change.EntryId.ShouldBe(entry.Id);
        change.Kind.ShouldBe(GlossaryChangeKind.Changed);
        change.Before.ShouldBe(First);
        change.After.ShouldBe(Second);
        change.AuthorId.ShouldBe(SomeoneElse);
        change.ChangedAt.ShouldBe(Now.AddHours(1));
    }

    [Fact]
    public void Change_WithAnOlderVersion_ShouldBeRefusedAndChangeNothing()
    {
        // Arrange
        GlossaryEntry entry = GlossaryEntry.Create(First, Author, Now);
        entry.Change(Second, SomeoneElse, seenVersion: 1, Now.AddHours(1));

        // Act
        Result result = entry.Change(Text("Shirriff", "Stróż"), Author, seenVersion: 1, Now.AddHours(2));

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("GlossaryEntry.ChangedMeanwhile");
        result.Error.Type.ShouldBe(TypeOfError.Conflict);
        entry.PolishTerm.ShouldBe(Second.PolishTerm);
        entry.Version.ShouldBe(2);
        entry.NewChanges.Count.ShouldBe(2);
    }

    [Fact]
    public void Change_WithAVersionTheEntryDoesNotHaveYet_ShouldBeRefusedAndChangeNothing()
    {
        // Arrange
        GlossaryEntry entry = GlossaryEntry.Create(First, Author, Now);

        // Act
        Result result = entry.Change(Second, SomeoneElse, seenVersion: 2, Now.AddHours(1));

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("GlossaryEntry.ChangedMeanwhile");
        entry.PolishTerm.ShouldBe(First.PolishTerm);
        entry.Version.ShouldBe(1);
        entry.NewChanges.Count.ShouldBe(1);
    }

    [Fact]
    public void Change_AfterSomeonePutTheOldTextBack_ShouldRefuseTheVersionFromBefore()
    {
        // Arrange: the text is the one the form saw again, but the form did not see the change and its undo.
        GlossaryEntry entry = GlossaryEntry.Create(First, Author, Now);
        entry.Change(Second, Author, seenVersion: 1, Now.AddHours(1));
        entry.Change(First, SomeoneElse, seenVersion: 2, Now.AddHours(2));

        // Act
        Result result = entry.Change(Second, Author, seenVersion: 1, Now.AddHours(3));

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("GlossaryEntry.ChangedMeanwhile");
        entry.PolishTerm.ShouldBe(First.PolishTerm);
        entry.NewChanges.Count.ShouldBe(3);
    }

    [Fact]
    public void Change_ToTheTextItHas_ShouldSucceedAndRecordNothingEvenWithAnOlderVersion()
    {
        // Arrange: the website sends the same PUT again when the first answer got lost.
        GlossaryEntry entry = GlossaryEntry.Create(First, Author, Now);
        entry.Change(Second, Author, seenVersion: 1, Now.AddHours(1));

        // Act
        Result result = entry.Change(Second, Author, seenVersion: 1, Now.AddHours(2));

        // Assert
        result.IsSuccess.ShouldBeTrue();
        entry.Version.ShouldBe(2);
        entry.NewChanges.Count.ShouldBe(2);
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
        entry.Version.ShouldBe(2);
        entry.NewChanges.Count.ShouldBe(2);
        GlossaryChange change = entry.NewChanges[^1];
        change.Id.ShouldNotBe(GlossaryChangeId.Empty);
        change.EntryId.ShouldBe(entry.Id);
        change.Kind.ShouldBe(GlossaryChangeKind.Removed);
        change.Before.ShouldBe(First);
        change.After.ShouldBeNull();
        change.AuthorId.ShouldBe(SomeoneElse);
        change.ChangedAt.ShouldBe(Now.AddHours(1));
    }

    [Fact]
    public void Remove_ARemovedEntry_ShouldRecordNothing()
    {
        // Arrange
        GlossaryEntry entry = GlossaryEntry.Create(First, Author, Now);
        entry.Remove(Author, Now.AddHours(1));

        // Act
        entry.Remove(SomeoneElse, Now.AddHours(2));

        // Assert
        entry.Version.ShouldBe(2);
        entry.NewChanges.Count.ShouldBe(2);
    }

    [Fact]
    public void Change_ARemovedEntry_ShouldBeNotFoundEvenWithTheSameText()
    {
        // Arrange
        GlossaryEntry entry = GlossaryEntry.Create(First, Author, Now);
        entry.Remove(Author, Now.AddHours(1));

        // Act
        Result result = entry.Change(First, Author, entry.Version, Now.AddHours(2));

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

    private static GlossaryEntryText Text(string englishTerm, string polishTerm) =>
        GlossaryEntryText.Create(englishTerm, polishTerm, "strażnik porządku", ["Szeryfka"], warnsWhenMissing: true).Value;
}

using LotroKoniecDev.SharedKernel.Enums;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.ValueObjects;

namespace LotroKoniecDev.TranslationSystem.Domain.Tests.Unit.Tests.Aggregates.GlossaryEntryAggregate;

public sealed class GlossaryNoteTests
{
    [Fact]
    public void Create_UsableNote_ShouldKeepItOnOneLine()
    {
        // Act
        Result<GlossaryNote> result = GlossaryNote.Create(" lud, \n nie\u200B broń ");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Value.ShouldBe("lud, nie broń");
        result.Value.ToString().ShouldBe("lud, nie broń");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" \t")]
    [InlineData("\0")]
    [InlineData("\u200B")]
    public void Create_Blank_ShouldFail(string? value)
    {
        // Act: an entry with no note has none, never an empty one.
        Result<GlossaryNote> result = GlossaryNote.Create(value!);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("GlossaryEntry.Note.Blank");
        result.Error.Type.ShouldBe(TypeOfError.Validation);
    }
}

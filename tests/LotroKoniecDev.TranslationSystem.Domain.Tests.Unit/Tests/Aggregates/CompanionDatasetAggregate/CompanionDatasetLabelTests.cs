using LotroKoniecDev.SharedKernel.Enums;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CompanionDatasetAggregate.ValueObjects;

namespace LotroKoniecDev.TranslationSystem.Domain.Tests.Unit.Tests.Aggregates.CompanionDatasetAggregate;

public sealed class CompanionDatasetLabelTests
{
    [Fact]
    public void Create_WithSpacesAround_ShouldTrimThem()
    {
        // Act
        Result<CompanionDatasetLabel> result = CompanionDatasetLabel.Create(" Update 50.4 ");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Value.ShouldBe("Update 50.4");
        result.Value.ToString().ShouldBe("Update 50.4");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\0")]
    public void Create_Blank_ShouldFail(string? value)
    {
        // Act: PostgreSQL refuses U+0000, so a text of nothing else is blank too.
        Result<CompanionDatasetLabel> result = CompanionDatasetLabel.Create(value!);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("CompanionDataset.Label.NullOrEmpty");
        result.Error.Type.ShouldBe(TypeOfError.Validation);
    }

    [Fact]
    public void Create_AtMaxLength_ShouldSucceed()
    {
        // Arrange: the spaces around it do not count.
        string atLimit = $" {new string('l', 100)} ";

        // Act
        Result<CompanionDatasetLabel> result = CompanionDatasetLabel.Create(atLimit);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Value.Length.ShouldBe(100);
    }

    [Fact]
    public void Create_OverMaxLength_ShouldFail()
    {
        // Act
        Result<CompanionDatasetLabel> result = CompanionDatasetLabel.Create(new string('l', 101));

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe("CompanionDataset.Label.LongerThanAllowed");
        result.Error.Message.ShouldBe("The label exceeds maximum length of 100.");
        result.Error.Type.ShouldBe(TypeOfError.Validation);
    }

    [Fact]
    public void Create_CharacterTheDatabaseRefuses_ShouldTakeItOut()
    {
        // Act
        Result<CompanionDatasetLabel> result = CompanionDatasetLabel.Create("Update\0 50.4");

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Value.ShouldBe("Update 50.4");
    }

    [Fact]
    public void Equality_ShouldFollowTheValue()
    {
        // Act
        CompanionDatasetLabel first = CompanionDatasetLabel.Create("Update 50.4").Value;
        CompanionDatasetLabel same = CompanionDatasetLabel.Create("Update 50.4").Value;
        CompanionDatasetLabel other = CompanionDatasetLabel.Create("Something else").Value;

        // Assert
        first.ShouldBe(same);
        first.ShouldNotBe(other);
    }
}

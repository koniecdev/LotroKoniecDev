using LotroKoniecDev.SharedKernel.BuildingBlocks;
using LotroKoniecDev.SharedKernel.Enums;
using LotroKoniecDev.TranslationSystem.API.Extensions;
using Microsoft.AspNetCore.Mvc;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Extensions;

public sealed class ErrorExtensionsTests
{
    [Theory]
    [InlineData(TypeOfError.PreconditionFailed, 412, "Precondition Failed")]
    [InlineData(TypeOfError.PreconditionRequired, 428, "Precondition Required")]
    public void ToProblemDetails_ForARefusedPrecondition_ShouldCarryItsStatusAndTitle(
        TypeOfError type, int expectedStatus, string expectedTitle)
    {
        // Arrange
        Error error = new("Some.Code", "Some message.", type);

        // Act
        ProblemDetails problem = error.ToProblemDetails();

        // Assert
        problem.Status.ShouldBe(expectedStatus);
        problem.Title.ShouldBe(expectedTitle);
    }
}

using LotroKoniecDev.TranslationSystem.API.ExceptionHandlers;
using LotroKoniecDev.TranslationSystem.Persistence.Consts;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;
using NSubstitute;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.ExceptionHandlers;

/// <summary>
/// Only the index of the pair is a race between two people; any other unique violation is a bug and stays
/// a 500 (spec 0024).
/// </summary>
public sealed class GlossaryEntryConflictExceptionHandlerTests
{
    [Fact]
    public async Task TryHandleAsync_ForAUniqueViolationOnThePairIndex_ShouldReturn409()
    {
        // Arrange
        DbUpdateException exception = WithPostgresError(
            PostgresErrorCodes.UniqueViolation, GlossaryEntryIndexNames.OneEntryPerPair);

        // Act
        (bool handled, DefaultHttpContext context, ProblemDetails? problemDetails) = await HandleAsync(exception);

        // Assert
        handled.ShouldBeTrue();
        context.Response.StatusCode.ShouldBe(StatusCodes.Status409Conflict);
        problemDetails.ShouldNotBeNull().Status.ShouldBe(StatusCodes.Status409Conflict);
        problemDetails.Extensions["errorCode"].ShouldBe("Db.ConcurrencyConflict");
    }

    [Theory]
    [InlineData(PostgresErrorCodes.UniqueViolation, "PK_GlossaryEntries")]
    [InlineData(PostgresErrorCodes.UniqueViolation, "IX_TranslationProposals_OneWaitingPerTranslation")]
    [InlineData(PostgresErrorCodes.ForeignKeyViolation, GlossaryEntryIndexNames.OneEntryPerPair)]
    public async Task TryHandleAsync_ForAnyOtherDatabaseError_ShouldNotHandle(string sqlState, string constraintName)
    {
        // Arrange
        DbUpdateException exception = WithPostgresError(sqlState, constraintName);

        // Act
        (bool handled, DefaultHttpContext context, ProblemDetails? problemDetails) = await HandleAsync(exception);

        // Assert
        handled.ShouldBeFalse();
        problemDetails.ShouldBeNull();
        context.Response.StatusCode.ShouldBe(StatusCodes.Status200OK);
    }

    [Fact]
    public async Task TryHandleAsync_ForABarePostgresException_ShouldNotHandle()
    {
        // Arrange: the index answers at the statement, so EF always wraps it.
        PostgresException exception = new(
            "duplicate key", "ERROR", "ERROR", PostgresErrorCodes.UniqueViolation,
            constraintName: GlossaryEntryIndexNames.OneEntryPerPair);

        // Act
        (bool handled, _, _) = await HandleAsync(exception);

        // Assert
        handled.ShouldBeFalse();
    }

    [Theory]
    [InlineData("Production", "The resource was modified by another request. Please refresh and try again.")]
    [InlineData("Development", "duplicate key")]
    [InlineData("Testing", "duplicate key")]
    public async Task TryHandleAsync_ForAUniqueViolationOnThePairIndex_ShouldNotShowTheDatabasesTextInProduction(
        string environmentName, string expectedDetail)
    {
        // Arrange
        DbUpdateException exception = WithPostgresError(
            PostgresErrorCodes.UniqueViolation, GlossaryEntryIndexNames.OneEntryPerPair);

        // Act
        (_, _, ProblemDetails? problemDetails) = await HandleAsync(exception, environmentName);

        // Assert
        problemDetails.ShouldNotBeNull().Detail.ShouldBe(expectedDetail);
    }

    private static DbUpdateException WithPostgresError(string sqlState, string constraintName)
        => new(
            "An error occurred while saving the entity changes.",
            new PostgresException("duplicate key", "ERROR", "ERROR", sqlState, constraintName: constraintName));

    private static async Task<(bool Handled, DefaultHttpContext Context, ProblemDetails? ProblemDetails)> HandleAsync(
        Exception exception,
        string environmentName = "Production")
    {
        ProblemDetails? captured = null;
        IProblemDetailsService problemDetailsService = Substitute.For<IProblemDetailsService>();
        problemDetailsService
            .When(service => service.WriteAsync(Arg.Any<ProblemDetailsContext>()))
            .Do(call => captured = call.Arg<ProblemDetailsContext>()!.ProblemDetails);

        IHostEnvironment environment = Substitute.For<IHostEnvironment>();
        environment.EnvironmentName.Returns(environmentName);

        GlossaryEntryConflictExceptionHandler handler = new(
            NullLogger<GlossaryEntryConflictExceptionHandler>.Instance,
            environment,
            problemDetailsService);

        DefaultHttpContext context = new();
        bool handled = await handler.TryHandleAsync(context, exception, CancellationToken.None);

        return (handled, context, captured);
    }
}

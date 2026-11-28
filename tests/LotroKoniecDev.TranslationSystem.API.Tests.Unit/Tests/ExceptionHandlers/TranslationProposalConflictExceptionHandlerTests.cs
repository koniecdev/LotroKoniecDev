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
/// Only the one-waiting index is a race the caller can retry; any other unique violation is a bug and stays
/// a 500 (owner decision of 2026-11-28, #1384).
/// </summary>
public sealed class TranslationProposalConflictExceptionHandlerTests
{
    [Fact]
    public async Task TryHandleAsync_ForAUniqueViolationOnTheOneWaitingIndex_ShouldReturn409()
    {
        // Arrange
        DbUpdateException exception = WithPostgresError(
            PostgresErrorCodes.UniqueViolation, TranslationProposalIndexNames.OneWaitingPerTranslation);

        // Act
        (bool handled, DefaultHttpContext context, ProblemDetails? problemDetails) = await HandleAsync(exception);

        // Assert
        handled.ShouldBeTrue();
        context.Response.StatusCode.ShouldBe(StatusCodes.Status409Conflict);
        problemDetails.ShouldNotBeNull().Status.ShouldBe(StatusCodes.Status409Conflict);
        problemDetails.Extensions["errorCode"].ShouldBe("Db.ConcurrencyConflict");
    }

    [Theory]
    [InlineData(PostgresErrorCodes.UniqueViolation, "PK_TranslationProposals")]
    [InlineData(PostgresErrorCodes.UniqueViolation, "IX_Translations_FileId_GossipId")]
    [InlineData(PostgresErrorCodes.ForeignKeyViolation, TranslationProposalIndexNames.OneWaitingPerTranslation)]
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
            constraintName: TranslationProposalIndexNames.OneWaitingPerTranslation);

        // Act
        (bool handled, _, _) = await HandleAsync(exception);

        // Assert
        handled.ShouldBeFalse();
    }

    private static DbUpdateException WithPostgresError(string sqlState, string constraintName)
        => new(
            "An error occurred while saving the entity changes.",
            new PostgresException("duplicate key", "ERROR", "ERROR", sqlState, constraintName: constraintName));

    private static async Task<(bool Handled, DefaultHttpContext Context, ProblemDetails? ProblemDetails)> HandleAsync(
        Exception exception)
    {
        ProblemDetails? captured = null;
        IProblemDetailsService problemDetailsService = Substitute.For<IProblemDetailsService>();
        problemDetailsService
            .When(service => service.WriteAsync(Arg.Any<ProblemDetailsContext>()))
            .Do(call => captured = call.Arg<ProblemDetailsContext>()!.ProblemDetails);

        // Production, so the ProblemDetails carries no exception detail.
        IHostEnvironment environment = Substitute.For<IHostEnvironment>();
        environment.EnvironmentName.Returns("Production");

        TranslationProposalConflictExceptionHandler handler = new(
            NullLogger<TranslationProposalConflictExceptionHandler>.Instance,
            environment,
            problemDetailsService);

        DefaultHttpContext context = new();
        bool handled = await handler.TryHandleAsync(context, exception, CancellationToken.None);

        return (handled, context, captured);
    }
}

using LotroKoniecDev.TranslationSystem.API.Extensions;
using LotroKoniecDev.TranslationSystem.Persistence.Consts;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LotroKoniecDev.TranslationSystem.API.ExceptionHandlers;

/// <summary>
/// Two saves on one row at once: the second inserts its proposal before it updates the row, so it meets
/// the one-waiting index before the row's concurrency token (spec 0014). It answers like the token does, so
/// the website does not retry it. Only that one index: any other unique violation is a bug and stays a 500.
/// </summary>
internal sealed partial class TranslationProposalConflictExceptionHandler : IExceptionHandler
{
    private readonly ILogger<TranslationProposalConflictExceptionHandler> _logger;
    private readonly IHostEnvironment _environment;
    private readonly IProblemDetailsService _problemDetailsService;

    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        if (exception is not DbUpdateException
            {
                InnerException: PostgresException
                {
                    SqlState: PostgresErrorCodes.UniqueViolation,
                    ConstraintName: TranslationProposalIndexNames.OneWaitingPerTranslation
                } postgresException
            })
        {
            return false;
        }

        ProblemDetails problemDetails = new()
        {
            Status = StatusCodes.Status409Conflict,
            Type = "https://developer.mozilla.org/en-US/docs/Web/HTTP/Status/409",
            Title = "Concurrency conflict",
            Detail = "The resource was modified by another request. Please refresh and try again.",
            Extensions = { ["errorCode"] = "Db.ConcurrencyConflict" }
        };

        if (_environment.IsDevelopment() || _environment.IsTesting())
        {
            problemDetails.Detail = postgresException.MessageText;
        }

        // Warning: the same line covers a real race and a broken statement order, which needs a look (#977).
        LogProposalConflict(_logger, postgresException, postgresException.MessageText);

        httpContext.Response.StatusCode = problemDetails.Status!.Value;

        await _problemDetailsService.WriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = problemDetails
        });

        return true;
    }

    public TranslationProposalConflictExceptionHandler(
        ILogger<TranslationProposalConflictExceptionHandler> logger,
        IHostEnvironment environment,
        IProblemDetailsService problemDetailsService)
    {
        _logger = logger;
        _environment = environment;
        _problemDetailsService = problemDetailsService;
    }

    [LoggerMessage(EventId = EventIds.TranslationProposalConflict, Level = LogLevel.Warning,
        Message = "A second waiting proposal was refused: {Message}")]
    private static partial void LogProposalConflict(ILogger logger, Exception exception, string message);
}

using System.Diagnostics.CodeAnalysis;
using LotroKoniecDev.TranslationSystem.API.Extensions;
using LotroKoniecDev.TranslationSystem.Persistence.Consts;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace LotroKoniecDev.TranslationSystem.API.ExceptionHandlers;

/// <summary>
/// Two requests add the same glossary pair at once, two people or a double click: both handlers find no pair,
/// and the unique index refuses the second one (spec 0024). The answer has the code of a pair that is there
/// already, because that is what happened. Any other unique violation is a bug and stays a 500.
/// </summary>
internal sealed partial class GlossaryEntryConflictExceptionHandler : IExceptionHandler
{
    private readonly ILogger<GlossaryEntryConflictExceptionHandler> _logger;
    private readonly IHostEnvironment _environment;
    private readonly IProblemDetailsService _problemDetailsService;

    public async ValueTask<bool> TryHandleAsync(
        HttpContext httpContext,
        Exception exception,
        CancellationToken cancellationToken)
    {
        if (!IsTakenPair(exception, out PostgresException? refusal))
        {
            return false;
        }

        ProblemDetails problemDetails = new()
        {
            Status = StatusCodes.Status409Conflict,
            Type = "https://developer.mozilla.org/en-US/docs/Web/HTTP/Status/409",
            Title = "Conflict",
            Detail = "The glossary already has this pair.",
            Extensions = { ["errorCode"] = "GlossaryEntry.AlreadyExists" }
        };

        if (_environment.IsDevelopment() || _environment.IsTesting())
        {
            problemDetails.Detail = refusal.MessageText;
        }

        // Information: a double click on the form is enough to cause it (#977).
        LogGlossaryConflict(_logger, refusal.MessageText);

        httpContext.Response.StatusCode = problemDetails.Status!.Value;

        await _problemDetailsService.WriteAsync(new ProblemDetailsContext
        {
            HttpContext = httpContext,
            ProblemDetails = problemDetails
        });

        return true;
    }

    /// <summary>The unique index refused a pair that another write took first.</summary>
    internal static bool IsTakenPair(Exception exception, [NotNullWhen(true)] out PostgresException? refusal)
    {
        refusal = exception is DbUpdateException
        {
            InnerException: PostgresException
            {
                SqlState: PostgresErrorCodes.UniqueViolation,
                ConstraintName: GlossaryEntryIndexNames.OneEntryPerPair
            } postgresException
        }
            ? postgresException
            : null;

        return refusal is not null;
    }

    public GlossaryEntryConflictExceptionHandler(
        ILogger<GlossaryEntryConflictExceptionHandler> logger,
        IHostEnvironment environment,
        IProblemDetailsService problemDetailsService)
    {
        _logger = logger;
        _environment = environment;
        _problemDetailsService = problemDetailsService;
    }

    [LoggerMessage(EventId = EventIds.GlossaryEntryConflict, Level = LogLevel.Information,
        Message = "A second glossary entry with the same pair was refused: {Message}")]
    private static partial void LogGlossaryConflict(ILogger logger, string message);
}

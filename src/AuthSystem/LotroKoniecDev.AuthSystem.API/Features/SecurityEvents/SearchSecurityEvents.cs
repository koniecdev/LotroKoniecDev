using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using LotroKoniecDev.AuthSystem.API.ApiErrors;
using LotroKoniecDev.AuthSystem.API.Common;
using LotroKoniecDev.AuthSystem.API.Extensions;
using LotroKoniecDev.AuthSystem.Contracts.Features.SecurityEvents;
using LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationUsers.Entities;
using LotroKoniecDev.AuthSystem.Persistence.DbContexts;
using LotroKoniecDev.AuthSystem.Persistence.SecurityEvents;
using LotroKoniecDev.SharedKernel.Messaging;
using LotroKoniecDev.SharedKernel.Monads;

namespace LotroKoniecDev.AuthSystem.API.Features.SecurityEvents;

/// <summary>
/// The admin's read-only view of what happened to one account (spec 0015, ADR-0075 §6). The account is
/// found by its exact current e-mail, then by its exact username. An erased account has neither any more,
/// so its kept events are out of this search's reach.
/// </summary>
internal sealed class SearchSecurityEvents : IApiEndpoint
{
    public const int PageSize = 100;

    /// <summary>
    /// Identity's address column holds 256 characters, and every username is shorter.
    /// </summary>
    private const int AccountMaxLength = 256;

    internal sealed record Query(
        string Account,
        DateTimeOffset? OlderThanOccurredAt,
        Guid? OlderThanId,
        bool HideSignIns) : IQuery<Result<SecurityEventsResponse>>;

    internal sealed class Handler : IQueryHandler<Query, Result<SecurityEventsResponse>>
    {
        private readonly UserManager<ApplicationUser> _userManager;
        private readonly AuthDbContext _db;

        public async ValueTask<Result<SecurityEventsResponse>> Handle(Query query, CancellationToken cancellationToken)
        {
            string account = (query.Account ?? string.Empty).Trim();
            // No address or username holds a control character, and PostgreSQL refuses a NUL in a query.
            if (account.Length is 0 or > AccountMaxLength || account.Any(char.IsControl))
            {
                return Result.Failure<SecurityEventsResponse>(AuthErrors.InvalidSecurityEventSearch(
                    $"Account must be an e-mail or a username of 1 to {AccountMaxLength} characters, with no control characters."));
            }

            if (query.OlderThanOccurredAt is null != query.OlderThanId is null)
            {
                return Result.Failure<SecurityEventsResponse>(AuthErrors.InvalidSecurityEventSearch(
                    "OlderThanOccurredAt and OlderThanId go together."));
            }

            // No '@' test: a username from before #334 may contain one (ADR-0022).
            ApplicationUser? user = await _userManager.FindByEmailAsync(account)
                                    ?? await _userManager.FindByNameAsync(account);
            if (user is null)
            {
                return Result.Failure<SecurityEventsResponse>(AuthErrors.UserNotFound);
            }

            Guid accountId = user.Id;
            IQueryable<SecurityEvent> events = _db.SecurityEvents
                .AsNoTracking()
                .Where(securityEvent => securityEvent.SubjectUserId == accountId);

            if (query.HideSignIns)
            {
                events = events.Where(securityEvent =>
                    securityEvent.Kind != SecurityEventKind.SignInSucceeded
                    && securityEvent.Kind != SecurityEventKind.SignInRefused
                    && securityEvent.Kind != SecurityEventKind.LockoutStarted);
            }

            if (query is { OlderThanOccurredAt: { } olderThanOccurredAt, OlderThanId: { } olderThanId })
            {
                events = events.Where(securityEvent =>
                    securityEvent.OccurredAt < olderThanOccurredAt
                    || securityEvent.OccurredAt == olderThanOccurredAt && securityEvent.Id.CompareTo(olderThanId) < 0);
            }

            // One row more than a page says whether an older page exists.
            List<SecurityEvent> page = await events
                .OrderByDescending(securityEvent => securityEvent.OccurredAt)
                .ThenByDescending(securityEvent => securityEvent.Id)
                .Take(PageSize + 1)
                .ToListAsync(cancellationToken);

            SecurityEventsResponse response = new(
                AccountId: user.Id,
                UserName: user.UserName ?? string.Empty,
                Email: user.Email ?? string.Empty,
                Events: [.. page.Take(PageSize).Select(ToResponse)],
                HasOlder: page.Count > PageSize);

            return Result.Success(response);
        }

        public Handler(UserManager<ApplicationUser> userManager, AuthDbContext db)
        {
            _userManager = userManager;
            _db = db;
        }

        private static SecurityEventResponse ToResponse(SecurityEvent securityEvent) =>
            new(
                securityEvent.Id,
                securityEvent.OccurredAt,
                securityEvent.Kind.ToString(),
                securityEvent.Actor.ToString(),
                securityEvent.IpAddress?.ToString(),
                securityEvent.UserAgent,
                securityEvent.MaskedEmail,
                securityEvent.MaskedNewEmail,
                securityEvent.Reason?.ToString());
    }

    public void MapEndpoint(IEndpointRouteBuilder endpointRouteBuilder)
    {
        endpointRouteBuilder.MapPost("auth/admin/security-events/search", async (
                SearchSecurityEventsRequest request,
                IQueryHandler<Query, Result<SecurityEventsResponse>> handler,
                CancellationToken cancellationToken) =>
            {
                Query query = new(
                    request.Account,
                    request.OlderThanOccurredAt,
                    request.OlderThanId,
                    request.HideSignIns);

                Result<SecurityEventsResponse> queryResult = await handler.Handle(query, cancellationToken);

                return queryResult.IsSuccess
                    ? Results.Ok(queryResult.Value)
                    : Results.Problem(queryResult.Error.ToProblemDetails());
            })
            .RequireAuthorization(AdminTokenPolicy.Name)
            .WithName(nameof(SearchSecurityEvents))
            .WithTags("Admin")
            .Produces<SecurityEventsResponse>(StatusCodes.Status200OK)
            .ProducesProblem(StatusCodes.Status400BadRequest)
            .ProducesProblem(StatusCodes.Status401Unauthorized)
            .ProducesProblem(StatusCodes.Status403Forbidden)
            .ProducesProblem(StatusCodes.Status404NotFound);
    }
}

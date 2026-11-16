using System.Net;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using LotroKoniecDev.AuthSystem.API.Extensions;
using LotroKoniecDev.AuthSystem.API.Services.RateLimiting;
using LotroKoniecDev.AuthSystem.Persistence.DbContexts;
using LotroKoniecDev.AuthSystem.Persistence.SecurityEvents;

namespace LotroKoniecDev.AuthSystem.API.SecurityEvents;

/// <summary>
/// The only way to write a security event (ADR-0075). An event joins the save of the change it describes;
/// an event with no change of its own is saved at once, before its effect.
/// </summary>
/// <remarks>
/// Add an event right before the call that commits the change, and after any <c>CheckPasswordAsync</c>:
/// a password rehash saves too, and would commit the event early. Never read the change tracker between
/// the account edit and Identity's save (<c>Entries()</c>, <c>HasChanges()</c>, <c>Entry(user)</c>): a
/// change detection there hides the edit from the save-time guard.
/// </remarks>
internal sealed class SecurityEventWriter
{
    private readonly AuthDbContext _db;
    private readonly IServiceScopeFactory _serviceScopeFactory;
    private readonly IHttpContextAccessor _httpContextAccessor;
    private readonly RateLimitPartitionKeyResolver _partitionKeyResolver;
    private readonly TimeProvider _timeProvider;

    /// <summary>
    /// Stamps the event with the time and with the address and browser of the current request. An event
    /// the system causes carries neither.
    /// </summary>
    /// <param name="email">The account's address when the event happens. It is stored masked.</param>
    /// <param name="newEmail">The address an e-mail change moves the account to. It is stored masked.</param>
    public SecurityEvent Describe(
        Guid subjectUserId,
        SecurityEventKind kind,
        SecurityEventActor actor,
        string? email,
        string? newEmail = null,
        SecurityEventReason? reason = null)
    {
        HttpContext? httpContext = actor is SecurityEventActor.System ? null : _httpContextAccessor.HttpContext;

        return SecurityEvent.Create(
            subjectUserId: subjectUserId,
            kind: kind,
            actor: actor,
            occurredAt: _timeProvider.GetUtcNow(),
            ipAddress: httpContext is null ? null : ClientAddressOf(httpContext),
            userAgent: httpContext is null ? null : ClientUserAgentOf(httpContext),
            maskedEmail: Mask(email),
            maskedNewEmail: Mask(newEmail),
            reason: reason);
    }

    /// <summary>
    /// Only adds the events; the caller's own save commits them with its change.
    /// </summary>
    public void Record(params SecurityEvent[] securityEvents)
    {
        _db.SecurityEvents.AddRange(securityEvents);
    }

    /// <summary>
    /// Commits the events in the save of <paramref name="change"/>. A refused or failed change takes them
    /// out again, so a later save in the same request cannot commit an event that did not happen.
    /// </summary>
    public async Task<IdentityResult> RecordWithAsync(
        Func<Task<IdentityResult>> change,
        params SecurityEvent[] securityEvents)
    {
        Record(securityEvents);

        IdentityResult result;
        try
        {
            result = await change();
        }
        catch
        {
            Discard(securityEvents);
            throw;
        }

        if (!result.Succeeded)
        {
            Discard(securityEvents);
        }

        return result;
    }

    /// <summary>
    /// Saves the event on its own, in its own scope, so nothing else the request has changed goes with
    /// it. For an event that changes nothing, saved before its effect. Never cancelled: a visitor who
    /// drops the connection must not take the event with them.
    /// </summary>
    public async Task RecordNowAsync(SecurityEvent securityEvent)
    {
        await using AsyncServiceScope scope = _serviceScopeFactory.CreateAsyncScope();
        AuthDbContext dbContext = scope.ServiceProvider.GetRequiredService<AuthDbContext>();
        dbContext.SecurityEvents.Add(securityEvent);
        try
        {
            await dbContext.SaveChangesAsync(CancellationToken.None);
        }
        catch (DbUpdateException exception) when (IsPrimaryKeyClash(exception, dbContext))
        {
            // The id is new for every event, so the insert landed, its answer was lost, and EF's retry
            // sent it again (#962).
        }
    }

    public SecurityEventWriter(
        AuthDbContext db,
        IServiceScopeFactory serviceScopeFactory,
        IHttpContextAccessor httpContextAccessor,
        RateLimitPartitionKeyResolver partitionKeyResolver,
        TimeProvider timeProvider)
    {
        _db = db;
        _serviceScopeFactory = serviceScopeFactory;
        _httpContextAccessor = httpContextAccessor;
        _partitionKeyResolver = partitionKeyResolver;
        _timeProvider = timeProvider;
    }

    private void Discard(SecurityEvent[] securityEvents)
    {
        foreach (SecurityEvent securityEvent in securityEvents)
        {
            _db.Entry(securityEvent).State = EntityState.Detached;
        }
    }

    /// <summary>
    /// Only an endpoint the website calls for its visitor takes the forwarded address. Everywhere else the
    /// browser talks to this server directly, and a leaked key must not be able to name the address of a
    /// sign-in (ADR-0054 §3).
    /// </summary>
    private IPAddress? ClientAddressOf(HttpContext httpContext) =>
        IsWebsiteVisitorEndpoint(httpContext)
            ? _partitionKeyResolver.ResolveClientAddress(httpContext)
            : httpContext.Connection.RemoteIpAddress;

    private string? ClientUserAgentOf(HttpContext httpContext)
    {
        if (IsWebsiteVisitorEndpoint(httpContext))
        {
            return _partitionKeyResolver.ResolveClientUserAgent(httpContext);
        }

        string userAgent = httpContext.Request.Headers.UserAgent.ToString();
        return userAgent.Length == 0 ? null : userAgent;
    }

    private static bool IsWebsiteVisitorEndpoint(HttpContext httpContext) =>
        httpContext.GetEndpoint()?.Metadata.GetMetadata<WebsiteVisitorOrigin>() is not null;

    private static string? Mask(string? email) =>
        string.IsNullOrWhiteSpace(email) ? null : email.MaskEmail();

    private static bool IsPrimaryKeyClash(DbUpdateException exception, AuthDbContext dbContext) =>
        exception.InnerException is PostgresException { SqlState: PostgresErrorCodes.UniqueViolation } violation
        && string.Equals(
            violation.ConstraintName,
            dbContext.Model.FindEntityType(typeof(SecurityEvent))?.FindPrimaryKey()?.GetName(),
            StringComparison.Ordinal);
}

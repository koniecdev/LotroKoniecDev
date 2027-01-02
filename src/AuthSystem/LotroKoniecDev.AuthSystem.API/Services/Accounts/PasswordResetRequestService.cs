using Microsoft.AspNetCore.Identity;
using LotroKoniecDev.AuthSystem.API.Outbox;
using LotroKoniecDev.AuthSystem.API.Services.RateLimiting;
using LotroKoniecDev.AuthSystem.API.Services.ResponseTiming;
using LotroKoniecDev.AuthSystem.Domain.Aggregates.ApplicationUsers.Entities;
using LotroKoniecDev.AuthSystem.Persistence.DbContexts;

namespace LotroKoniecDev.AuthSystem.API.Services.Accounts;

/// <inheritdoc />
internal sealed class PasswordResetRequestService : IPasswordResetRequestService
{
    /// <summary>
    /// Lets every path verify exactly one hash.
    /// </summary>
    private static readonly string DummyPasswordHash =
        new PasswordHasher<ApplicationUser>().HashPassword(new ApplicationUser(), "DummyP@ssw0rd!");

    private readonly UserManager<ApplicationUser> _userManager;
    private readonly AuthDbContext _db;
    private readonly OutboxWriter _outboxWriter;
    private readonly IPasswordResetRequestThrottle _throttle;
    private readonly IResponseTimeFloor _responseTimeFloor;

    public async Task<TAnswer> RequestAsync<TAnswer>(
        string email,
        Func<PasswordResetRequestOutcome, TAnswer> answer,
        CancellationToken cancellationToken)
    {
        // Only a real account with a permit writes an outbox row (ADR-0059).
        return await _responseTimeFloor.HoldAsync(
            ResponseTimeFloors.AccountLookup,
            async () => answer(await QueueAsync(email, cancellationToken)));
    }

    public PasswordResetRequestService(
        UserManager<ApplicationUser> userManager,
        AuthDbContext db,
        OutboxWriter outboxWriter,
        IPasswordResetRequestThrottle throttle,
        IResponseTimeFloor responseTimeFloor)
    {
        _userManager = userManager;
        _db = db;
        _outboxWriter = outboxWriter;
        _throttle = throttle;
        _responseTimeFloor = responseTimeFloor;
    }

    private async Task<PasswordResetRequestOutcome> QueueAsync(string email, CancellationToken cancellationToken)
    {
        ApplicationUser? user = await _userManager.FindByEmailAsync(email);

        // On every path: a real account's path is only a cheap outbox insert, so a dummy hash only for
        // unknown addresses would make real accounts answer faster. The second layer under the floor
        // (ADR-0059 §5).
        _ = _userManager.PasswordHasher.VerifyHashedPassword(
            new ApplicationUser(), DummyPasswordHash, "DummyP@ssw0rd!");

        if (user is null)
        {
            return new PasswordResetRequestOutcome(PasswordResetRequestStatus.UnknownAddress);
        }

        // Only where a mail would really go out, so an unknown address spends nothing. The endpoint has no
        // caller in the product, but it is public, so it must not be the way around the page's budget.
        if (!_throttle.TryAcquire(user))
        {
            return new PasswordResetRequestOutcome(PasswordResetRequestStatus.Throttled);
        }

        // The dispatch processor creates the token and checks the deletion window when it sends
        // (ADR-0038 decision 2).
        _outboxWriter.Enqueue(new PasswordResetRequested(user.Id));
        await _db.SaveChangesAsync(cancellationToken);

        return new PasswordResetRequestOutcome(PasswordResetRequestStatus.Queued, user.Id);
    }
}

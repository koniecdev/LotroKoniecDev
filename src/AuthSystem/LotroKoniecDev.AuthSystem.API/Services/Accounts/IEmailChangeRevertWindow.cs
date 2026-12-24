namespace LotroKoniecDev.AuthSystem.API.Services.Accounts;

/// <summary>
/// The one clock behind the undo (ADR-0048), shared by the reservation (#684), the second cancel e-mail
/// (#685), the finalizer's erasure date, the confirm that decides whether a change arms a new undo and
/// the warning sent before it (#1789), and the number the revert e-mail prints.
/// </summary>
/// <remarks>
/// Measured from <c>EmailChangeRevertArmedAt</c>, stamped at the confirm. When the window ends, the chain
/// ends with it. The token is minted a moment later by the outbox processor, so the window closes
/// slightly before the link does (ADR-0048 rule 4), normally by seconds. A failing relay stretches the
/// gap, and a message replayed by hand from the dead-letter queue can stretch it to days (ADR-0036).
/// </remarks>
internal interface IEmailChangeRevertWindow
{
    /// <summary>
    /// The number the revert e-mail quotes, so it comes from the same place as the checks below.
    /// </summary>
    TimeSpan Lifespan { get; }

    /// <summary>
    /// <c>null</c> when nothing is armed, including a row with no timestamp.
    /// </summary>
    DateTimeOffset? ExpiresAt(DateTimeOffset? armedAt);

    bool IsLiveAt(DateTimeOffset? armedAt, DateTimeOffset moment);

    /// <summary>
    /// The cutoff for a database query: a row armed strictly after it is still live.
    /// </summary>
    DateTimeOffset LiveSince(DateTimeOffset moment);
}

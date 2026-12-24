namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared;

/// <summary>
/// The real clock, but the pause a timer starts with is divided by the same number every time. A background
/// service on it keeps the order of its production pauses, and a pause of 30 seconds takes one second or
/// less. A pause set later with <see cref="ITimer.Change"/> stays as long as it is; no service on this clock
/// does that.
/// </summary>
internal sealed class ShortPauseTimeProvider : TimeProvider
{
    private readonly int _divisor;

    public override ITimer CreateTimer(TimerCallback callback, object? state, TimeSpan dueTime, TimeSpan period) =>
        base.CreateTimer(callback, state, Shorten(dueTime), Shorten(period));

    public ShortPauseTimeProvider(int divisor)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(divisor);
        _divisor = divisor;
    }

    private TimeSpan Shorten(TimeSpan pause) =>
        pause == Timeout.InfiniteTimeSpan ? pause : pause / _divisor;
}

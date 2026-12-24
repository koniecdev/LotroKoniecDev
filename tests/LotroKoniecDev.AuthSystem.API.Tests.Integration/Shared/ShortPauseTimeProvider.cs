namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared;

/// <summary>
/// The real clock with every timer divided by the same number. A background service on it keeps the order
/// of its production pauses, but a pause of 30 seconds takes one second or less. The time it tells is the
/// real one.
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

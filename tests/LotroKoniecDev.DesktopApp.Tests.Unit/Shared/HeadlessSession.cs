using Avalonia.Headless;

namespace LotroKoniecDev.DesktopApp.Tests.Unit.Shared;

/// <summary>
/// Avalonia's headless session with one more <c>Dispatch</c>, for an async action with no value. Avalonia
/// takes such an action for a function that returns a task and hands the task back unawaited, so the test
/// goes on at the action's first wait and never sees a failure after it (#1689).
/// </summary>
public sealed class HeadlessSession : IDisposable
{
    private readonly HeadlessUnitTestSession _session = HeadlessUnitTestSession.StartNew(typeof(HeadlessTestApp));

    public Task Dispatch(Action action, CancellationToken cancellationToken) =>
        _session.Dispatch(action, cancellationToken);

    public Task Dispatch(Func<Task> action, CancellationToken cancellationToken) =>
        _session.Dispatch(
            async () =>
            {
                await action();
                return true;
            },
            cancellationToken);

    public Task<TResult> Dispatch<TResult>(Func<TResult> action, CancellationToken cancellationToken) =>
        _session.Dispatch(action, cancellationToken);

    public Task<TResult> Dispatch<TResult>(Func<Task<TResult>> action, CancellationToken cancellationToken) =>
        _session.Dispatch(action, cancellationToken);

    public void Dispose()
    {
        _session.Dispose();
    }
}

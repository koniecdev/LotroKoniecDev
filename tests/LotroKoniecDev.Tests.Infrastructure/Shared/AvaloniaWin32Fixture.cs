using System.Collections.Concurrent;
using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;

namespace LotroKoniecDev.Tests.Infrastructure.Shared;

/// <summary>
/// One Avalonia app on the real Windows platform for the whole test run, on its own STA thread.
/// Avalonia sets up once per process, and a window answers only on the thread that made it, so every
/// test runs its work there through <see cref="Run{T}"/>. No window is ever shown.
/// </summary>
public sealed class AvaloniaWin32Fixture : IDisposable
{
    private readonly BlockingCollection<Action> _work = new();
    private readonly Thread _thread;

    /// <summary>Set before the constructor returns, or the constructor throws.</summary>
    public IClassicDesktopStyleApplicationLifetime Lifetime { get; private set; } = null!;

    public T Run<T>(Func<T> work)
    {
        TaskCompletionSource<T> done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _work.Add(() =>
        {
            try
            {
                done.SetResult(work());
            }
            catch (Exception ex)
            {
                done.SetException(ex);
            }
        });
        return done.Task.GetAwaiter().GetResult();
    }

    public void Dispose()
    {
        _work.CompleteAdding();
        _thread.Join(TimeSpan.FromSeconds(10));
        _work.Dispose();
    }

    public AvaloniaWin32Fixture()
    {
        TaskCompletionSource started = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _thread = new Thread(() =>
        {
            try
            {
                AppBuilder.Configure<Avalonia.Application>()
                    .UsePlatformDetect()
                    .SetupWithClassicDesktopLifetime([]);
                Lifetime = Avalonia.Application.Current?.ApplicationLifetime as IClassicDesktopStyleApplicationLifetime
                    ?? throw new InvalidOperationException("Avalonia started without a desktop lifetime.");
                // No test window is ever shown, so with the default mode the first closed window would end
                // the dispatcher that every later test shares.
                Lifetime.ShutdownMode = ShutdownMode.OnExplicitShutdown;
                started.SetResult();
            }
            catch (Exception ex)
            {
                started.SetException(ex);
                return;
            }

            foreach (Action action in _work.GetConsumingEnumerable())
            {
                action();
            }
        })
        {
            IsBackground = true
        };
        _thread.SetApartmentState(ApartmentState.STA);
        _thread.Start();
        started.Task.GetAwaiter().GetResult();
    }
}

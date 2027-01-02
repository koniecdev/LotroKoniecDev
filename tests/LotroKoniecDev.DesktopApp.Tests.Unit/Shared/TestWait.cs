using System.Diagnostics;
using System.Globalization;
using System.Runtime.CompilerServices;
using Avalonia.Threading;

namespace LotroKoniecDev.DesktopApp.Tests.Unit.Shared;

/// <summary>
/// The one way a test of this suite waits for the app. A wait that runs out throws, so the test fails at
/// that wait and says what never came (#1861).
/// </summary>
internal static class TestWait
{
    /// <summary>
    /// More than a busy computer needs. It costs time only when a test fails. A stand-in that holds the app back
    /// uses it too, and then goes on with no error: the app catches what a stand-in throws.
    /// </summary>
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(30);

    private static readonly TimeSpan Pause = TimeSpan.FromMilliseconds(10);

    /// <param name="expression">The text of the condition, for the error. The compiler fills it in.</param>
    public static async Task WaitUntil(
        Func<bool> condition,
        TimeSpan? limit = null,
        [CallerArgumentExpression(nameof(condition))] string expression = "")
    {
        TimeSpan allowed = limit ?? Limit;
        long start = Stopwatch.GetTimestamp();

        while (true)
        {
            // Read the clock before the condition, so one that comes true in the last moment still counts.
            bool timedOut = Stopwatch.GetElapsedTime(start) >= allowed;
            if (condition())
            {
                RunPostedJobs();
                return;
            }

            if (timedOut)
            {
                throw new TimeoutException(
                    string.Create(CultureInfo.InvariantCulture, $"The test waited {allowed.TotalSeconds:0.##} s for: {expression}"));
            }

            await Task.Delay(Pause);
        }
    }

    /// <summary>
    /// The app sets some values in a post, such as the progress bar, and a wait can end ahead of that post. The
    /// test would then read the old value. A test that waits off the UI thread must not touch its dispatcher.
    /// </summary>
    private static void RunPostedJobs()
    {
        if (SynchronizationContext.Current is AvaloniaSynchronizationContext)
        {
            Dispatcher.UIThread.RunJobs();
        }
    }
}

using Avalonia;
using Avalonia.Threading;
using LotroKoniecDev.Application.Features.AppUpdating;
using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.DesktopApp.Presentation;
using LotroKoniecDev.DesktopApp.Presentation.ErrorReporting;
using LotroKoniecDev.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Extensions.Logging;

namespace LotroKoniecDev.DesktopApp;

public sealed class Program
{
    /// <summary>One file with no rotation keeps every line of a bug report in one place, so each line carries its date (#42).</summary>
    internal const string LogOutputTemplate = "{Timestamp:yyyy-MM-dd HH:mm:ss.fff} [{Level:u3}] {Message:lj}{NewLine}{Exception}";

    /// <summary>
    /// Debug on purpose, like the CLI's patcher.log: it is the trail players attach to a bug report, and
    /// it never leaves their machine unless they send it (#397).
    /// </summary>
    internal static readonly string LogFilePath = Path.Combine(DesktopAppDependencyInjection.DataFolder, "LotroPoPolsku.log");

    /// <summary>
    /// Also the Avalonia previewer's entry point, which it finds by this exact name. It must not need
    /// any services.
    /// </summary>
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UsePlatformDetect()
            .WithInterFont()
            .LogToTrace();

    [STAThread]
    private static int Main(string[] args)
    {
        // Whoever starts the elevated app picks its working folder, and a path relative to it (the
        // locator's data\ probe, a library Windows looks up there) must not land in the player's
        // folder (ADR-0069 amendment of 2026-11-18).
        Environment.CurrentDirectory = AppContext.BaseDirectory;

        // Before the logger and Avalonia, so a second copy writes nothing and opens no window.
        using RunningCopyClaim runningCopy = RunningCopyClaim.Create(new WindowsRunningMutexOpener());
        if (runningCopy.IsRefused)
        {
            AlreadyRunningMessage.Show();
            return 0;
        }

        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .WriteTo.File(
                LogFilePath,
                outputTemplate: LogOutputTemplate)
            .CreateLogger();

        // Right after the logger, so an exception that no code catches from here on leaves a line (#1672).
        using SerilogLoggerFactory loggerFactory = new();
        CrashRecorder crashRecorder = new(
            new CrashReportStore(DesktopAppDependencyInjection.DataFolder),
            new DesktopLogReader(LogFilePath),
            ErrorReportVersions.Current(DesktopAppDependencyInjection.ReadStampedVersion()),
            loggerFactory.CreateLogger<CrashRecorder>());
        using UnhandledExceptionLog unhandledExceptions = UnhandledExceptionLog.Attach(
            loggerFactory.CreateLogger<UnhandledExceptionLog>(),
            crashRecorder,
            Log.CloseAndFlush,
            Dispatcher.UIThread);

        // Every copy runs as administrator, so no copy of ours can make Windows refuse a name: another
        // program holds it (#977). With neither name a second copy is not stopped, and the uninstaller
        // cannot ask to close this one.
        if (!runningCopy.GlobalHeld || !runningCopy.LocalHeld)
        {
            Log.Warning(
                "The app-running mutex could not be made (global: {GlobalHeld}, local: {LocalHeld}); another program holds the name",
                runningCopy.GlobalHeld,
                runningCopy.LocalHeld);
        }

        // Only the installer passes it, after a failed install: that one start skips the update (#1679).
        bool startedAfterFailedInstall = args.Contains(DesktopReleasePolicy.AfterFailedUpdateArgument, StringComparer.OrdinalIgnoreCase);

        try
        {
            using ServiceProvider serviceProvider = DesktopAppDependencyInjection.BuildServiceProvider();

            // One scope for the whole process, as in the CLI's TypeResolver. The view models are scoped,
            // like the handlers they inject, and ValidateScopes refuses to resolve a scoped service from
            // the root provider.
            using IServiceScope scope = serviceProvider.CreateScope();

            // Startup is raised once Avalonia is set up and just before the lifetime shows its main
            // window, so the start window set here is the first window the player sees. It runs the
            // update before anything of the main window is built (spec 0016).
            return BuildAvaloniaApp().StartWithClassicDesktopLifetime(
                args,
                lifetime => lifetime.Startup += (_, _) => AppStart.Wire(
                    lifetime,
                    scope.ServiceProvider,
                    crashRecorder,
                    startedAfterFailedInstall,
                    AppStart.MinimumDuration));
        }
#pragma warning disable S2139
        catch (Exception ex)
        {
            // A WinExe has no console, so without this line a failed start leaves no trace at all.
            unhandledExceptions.ReportFatal(ex);
            throw;
        }
#pragma warning restore S2139
        finally
        {
            Log.CloseAndFlush();
        }
    }
}

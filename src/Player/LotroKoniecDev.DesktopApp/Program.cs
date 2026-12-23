using Avalonia;
using Avalonia.Threading;
using LotroKoniecDev.Application.Features.AppUpdating;
using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.DesktopApp.Presentation;
using LotroKoniecDev.DesktopApp.Presentation.ErrorReporting;
using LotroKoniecDev.DesktopApp.Presentation.Uninstall;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Infrastructure.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Core;
using Serilog.Extensions.Logging;

namespace LotroKoniecDev.DesktopApp;

public sealed class Program
{
    /// <summary>The log keeps many starts of the app in one file, so each line carries its date (#42).</summary>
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

    internal static Logger OpenLog(string logFilePath)
    {
        DesktopLogMover mover = new(logFilePath);
        Result<bool> moved = mover.MoveWhenFull();

        Logger logger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .WriteTo.File(
                logFilePath,
                outputTemplate: LogOutputTemplate)
            .CreateLogger();

        if (moved.IsFailure)
        {
            logger.Warning("{Error}", moved.Error.Message);
        }
        else if (moved.Value)
        {
            logger.Information("The log was full, so its older lines are in {OldLogName}", Path.GetFileName(mover.OldLogPath));
        }

        return logger;
    }

    [STAThread]
    private static int Main(string[] args)
    {
        // Whoever starts the app picks its working folder, such as the Windows system folder after the
        // move from 0.2.x, and the locator's data\ probe is relative to it.
        Environment.CurrentDirectory = AppContext.BaseDirectory;

        // Only the uninstaller passes it (spec 0022). Its refusals below show nothing: the uninstall goes on anyway.
        bool restoringEnglish = args.Contains(EnglishRestoreQuestion.Argument, StringComparer.OrdinalIgnoreCase);

        // Before everything else, so a start as administrator touches no file and no lock (#1707).
        ElevationType? elevationType = AdminRightsCheck.Read();
        if (AdminRightsCheck.MustRefuse(elevationType))
        {
            if (!restoringEnglish)
            {
                AdminStartMessage.Show();
            }

            return 0;
        }

        // Before the logger and Avalonia, so a second copy writes nothing and opens no window.
        using RunningCopyClaim runningCopy = RunningCopyClaim.Create(new WindowsRunningMutexOpener());
        if (runningCopy.IsRefused)
        {
            if (!restoringEnglish)
            {
                AlreadyRunningMessage.Show();
            }

            return 0;
        }

        Log.Logger = OpenLog(LogFilePath);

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

        // Windows refuses a name only when another program holds it as another kind of object (#977). With
        // neither name a second copy is not stopped, and the uninstaller cannot ask to close this one.
        if (!runningCopy.GlobalHeld || !runningCopy.LocalHeld)
        {
            Log.Warning(
                "The app-running mutex could not be made (global: {GlobalHeld}, local: {LocalHeld}); another program holds the name",
                runningCopy.GlobalHeld,
                runningCopy.LocalHeld);
        }

        Log.Information("The app runs with the Windows elevation type {ElevationType}", elevationType);
        if (restoringEnglish)
        {
            return RestoreEnglish(unhandledExceptions);
        }

        CopyOldInstallData();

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

    /// <summary>The uninstaller logs the exit code, and goes on whatever it is.</summary>
    private static int RestoreEnglish(UnhandledExceptionLog unhandledExceptions)
    {
        try
        {
            RestoreEnglishOnUninstall.Run();
            return 0;
        }
        catch (Exception ex)
        {
            unhandledExceptions.ReportFatal(ex);
            return 1;
        }
        finally
        {
            Log.CloseAndFlush();
        }
    }

    /// <summary>Before the settings are read. A failure leaves the app with fresh settings, and the next start tries again.</summary>
    private static void CopyOldInstallData()
    {
        Result<int> copied = new OldInstallDataCopier(
            DesktopAppDependencyInjection.OldInstallDataFolder, DesktopAppDependencyInjection.DataFolder).CopyMissing();
        if (copied.IsFailure)
        {
            Log.Warning("{Error}", copied.Error.Message);
        }
        else if (copied.Value > 0)
        {
            Log.Information("Copied {Count} items from the older install under Program Files", copied.Value);
        }
    }
}

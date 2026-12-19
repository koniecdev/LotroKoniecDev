using LotroKoniecDev.Application.Extensions;
using LotroKoniecDev.Cli.Commands;
using LotroKoniecDev.Infrastructure;
using LotroKoniecDev.Infrastructure.Windows;
using LotroKoniecDev.Infrastructure.Windows.DatFile;
using LotroKoniecDev.Cli.DependencyInjection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Serilog;
using Serilog.Events;
using Serilog.Extensions.Logging;
using Serilog.Filters;
using Spectre.Console;
using Spectre.Console.Cli;

namespace LotroKoniecDev.Cli;

public sealed class Program
{
    private static readonly Func<LogEvent, bool> FromGameSearch = Matching.FromSource<DatFileLocator>();

    internal static ServiceCollection CreateServices()
    {
        ServiceCollection services = new();
        services.AddLogging(builder => builder.AddSerilog());
        services.AddApplicationServices();
        services.AddInfrastructureServices();
        services.AddWindowsInfrastructureServices();
        services.AddCliServices();
        return services;
    }

    /// <summary>
    /// With the handler set, Spectre returns its exit code for every exception and never its own -1. The
    /// lambda returns that code, so C# picks Spectre's <c>Func</c> overload: the <c>Action</c> one returns -1.
    /// </summary>
    internal static CommandApp CreateApp(IServiceCollection services, CliExceptionHandler exceptionHandler)
    {
        CommandApp app = new(new TypeRegistrar(services));

        app.Configure(config =>
        {
            config.SetApplicationName("LotroKoniecDev");
            config.SetExceptionHandler((exception, _) => exceptionHandler.Handle(exception));

            config.AddCommand<ExportCommand>("export")
                  .WithDescription("EXPORT texts from game");

            config.AddCommand<PatchCommand>("patch")
                  .WithDescription("PATCH (inject translations, even if the file is unchanged)");

            config.AddCommand<LaunchCommand>("launch")
                  .WithDescription("LAUNCH (patch if the file changed + play)");
        });

        return app;
    }

    /// <summary>
    /// The game search logs every place it looks (#1682), and the console already shows its progress lines,
    /// so the rest of its lines go to the file only, unless they are warnings.
    /// </summary>
    internal static bool IsShownOnConsole(LogEvent logEvent) =>
        logEvent.Level >= LogEventLevel.Warning || !FromGameSearch(logEvent);

    private static async Task<int> Main(string[] args)
    {
        // The file sink stays at Debug: it is the trail users attach to a bug report, full paths
        // included, and it never leaves their machine unless they send it. The console stays at
        // Information so the CLI output stays readable (#397).
        string logFilePath = Path.Combine(GlobalSettings.DataDir, "patcher.log");
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Debug()
            .WriteTo.Logger(console => console
                .Filter.ByIncludingOnly(IsShownOnConsole)
                .WriteTo.Console(restrictedToMinimumLevel: LogEventLevel.Information))
            .WriteTo.File(logFilePath,
                outputTemplate: "{Timestamp:HH:mm:ss.fff} [{Level:u3}] {Message:lj}{NewLine}{Exception}")
            .CreateLogger();

        CancellationTokenSource cancellationTokenSource = new();

        // Right after the logger, so an exception that no code catches from here on leaves a line (#1672).
        using SerilogLoggerFactory loggerFactory = new();
        using CliExceptionHandler exceptionHandler = CliExceptionHandler.Attach(
            loggerFactory.CreateLogger<CliExceptionHandler>(),
            AnsiConsole.Console,
            Log.CloseAndFlush,
            () => cancellationTokenSource.IsCancellationRequested);

        try
        {
            Console.CancelKeyPress += (_, e) =>
            {
                e.Cancel = true;
                cancellationTokenSource.Cancel();
                Console.WriteLine("Cancellation requested...");
            };

            CommandApp app = CreateApp(CreateServices(), exceptionHandler);
            return await app.RunAsync(args, cancellationTokenSource.Token);
        }
#pragma warning disable S2139
        catch (Exception ex)
        {
            // An async Main runs its finally and usings before .NET reports the exception, so the
            // handler is detached by then and writes no second line.
            exceptionHandler.ReportFatal(ex);
            throw;
        }
#pragma warning restore S2139
        finally
        {
            Log.CloseAndFlush();
        }
    }
}

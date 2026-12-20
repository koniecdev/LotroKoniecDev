using System.Reflection;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Extensions;
using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.DesktopApp.Presentation;
using LotroKoniecDev.DesktopApp.Presentation.Consent;
using LotroKoniecDev.DesktopApp.Presentation.ErrorReporting;
using LotroKoniecDev.DesktopApp.Presentation.Settings;
using LotroKoniecDev.Infrastructure;
using LotroKoniecDev.Infrastructure.Storage;
using LotroKoniecDev.Infrastructure.Windows;
using Microsoft.Extensions.DependencyInjection;
using Serilog;

namespace LotroKoniecDev.DesktopApp;

/// <summary>
/// The composition root: the same patcher handlers and adapters the CLI uses, plus the desktop UI in
/// place of the console (ADR-0033 §3).
/// </summary>
internal static class DesktopAppDependencyInjection
{
    /// <summary>The assembly metadata key the csproj stamps the version under (spec 0016).</summary>
    internal const string VersionMetadataKey = "DesktopVersion";

    /// <summary>
    /// The settings, the log, and the copies of the translation file „Graj” uses, with their small
    /// files. They sit next to the exe, in the player's own profile, where no other account can read them
    /// (ADR-0069, amendment of 2026-12-13). A developer build uses its own bin folder by the same rule.
    /// </summary>
    internal static readonly string DataFolder = Path.Combine(AppContext.BaseDirectory, "data");

    /// <summary>Where the installs up to 0.2.x kept them: for all users, under Program Files (x86).</summary>
    internal static readonly string OldInstallDataFolder = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86), "LotroPoPolsku", "data");

    internal static readonly string SettingsFilePath = Path.Combine(DataFolder, "config.json");

    /// <summary>The player's answer to the two consents, apart from the settings (spec 0021).</summary>
    internal static readonly string ConsentFilePath = Path.Combine(DataFolder, "consent.json");

    /// <remarks>
    /// The handlers' log lines go to Serilog's static logger, which <see cref="Program"/> points at the
    /// log file, as the CLI does.
    /// </remarks>
    public static ServiceProvider BuildServiceProvider() => BuildServiceProvider(replace: null);

    /// <param name="replace">Tests swap registrations here, before the graph is validated.</param>
    internal static ServiceProvider BuildServiceProvider(Action<IServiceCollection>? replace)
    {
        ServiceCollection services = new();
        services.AddLogging(builder => builder.AddSerilog());
        services.AddApplicationServices();
        services.AddInfrastructureServices();
        services.AddWindowsInfrastructureServices();
        services.AddPresentationServices();
        services.AddSingleton<ISettingsFile>(new SettingsFile(SettingsFilePath));
        services.AddSingleton<IConsentFile>(new SettingsFile(ConsentFilePath));
        services.AddSingleton<IUsageSessionStore>(new UsageSessionStore(DataFolder));
        services.AddSingleton<IFileProbe, FileProbe>();
        services.AddSingleton(new InstalledAppVersion(ReadStampedVersion()));
        services.AddSingleton<IDesktopPatchWorkspace>(new DesktopPatchWorkspace(DataFolder));
        services.AddSingleton<ISessionEndHold, WindowsSessionEndHold>();
        services.AddSingleton<IDesktopLogReader>(new DesktopLogReader(Program.LogFilePath));
        services.AddSingleton(serviceProvider => new ErrorReportLogSources(
            serviceProvider.GetRequiredService<IDesktopLogReader>(),
            serviceProvider.GetRequiredKeyedService<IDesktopLogReader>(InfrastructureDependencyInjection.InstallerLogReaderKey)));
        services.AddSingleton(_ => ComputerNames.Current());
        services.AddSingleton<IExplorer, WindowsExplorer>();
        services.AddSingleton<IClipboardKeeper, WindowsClipboardKeeper>();
        replace?.Invoke(services);

        // DI validation runs in every environment (#572). A handler that cannot be built stops the app
        // before any window opens, and Program writes the reason to the log file.
        return services.BuildServiceProvider(new ServiceProviderOptions
        {
            ValidateScopes = true,
            ValidateOnBuild = true
        });
    }

    /// <summary>A build with no stamp counts as a developer build, which never checks for updates.</summary>
    internal static string ReadStampedVersion() =>
        typeof(DesktopAppDependencyInjection).Assembly
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(attribute => attribute.Key == VersionMetadataKey)?.Value
        ?? "0.0.0";
}

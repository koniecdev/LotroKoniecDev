using LotroKoniecDev.Application;
using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.DesktopApp.Presentation.ErrorReporting;
using LotroKoniecDev.DesktopApp.Presentation.Settings;
using LotroKoniecDev.DesktopApp.Presentation.Start;
using LotroKoniecDev.DesktopApp.Presentation.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.DesktopApp.Presentation;

public static class PresentationDependencyInjection
{
    /// <remarks>
    /// Scoped, like the patcher handlers the view models inject. The exe resolves them from one scope
    /// that lives as long as the app, as the CLI does. The exe also registers the
    /// <see cref="ISettingsFile"/> and <see cref="IFileProbe"/> adapters, the
    /// <see cref="InstalledAppVersion"/> it was built with, the patch workspace in its data folder, the
    /// reader of its log, the <see cref="ComputerNames"/> a report must not hold, the Windows
    /// <see cref="ISessionEndHold"/>, the <see cref="IExplorer"/> and the <see cref="IClipboardKeeper"/>.
    /// </remarks>
    public static IServiceCollection AddPresentationServices(this IServiceCollection services)
    {
        services.AddScoped<ProgressBarViewModel>();

        // The handlers get the very progress bar the start window and the main window show.
        services.AddScoped<IProgress<OperationProgress>>(
            serviceProvider => serviceProvider.GetRequiredService<ProgressBarViewModel>());

        services.AddSingleton<IPathPicker, AvaloniaPathPicker>();
        services.AddScoped<DesktopSettingsStore>();
        services.AddScoped<GameFolderViewModel>();
        services.AddScoped<SettingsViewModel>();

        // One gate for every operation that reports to that bar, so two never run at once.
        services.AddScoped<OperationGate>();

        // A report of its own for each place that shows errors, so a new error in one never clears another (spec 0020).
        services.AddTransient<ErrorReportViewModel>();
        services.AddSingleton<ErrorReportScrubber>();
        services.AddSingleton<ErrorReportBuilder>();
        services.AddSingleton<ITextClipboard, AvaloniaTextClipboard>();

        services.AddScoped<StartWindowViewModel>();
        services.AddScoped<PatchAndPlayViewModel>();
        services.AddScoped<MainWindowViewModel>();

        return services;
    }
}

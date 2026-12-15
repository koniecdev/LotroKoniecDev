using LotroKoniecDev.DesktopApp.Presentation.Uninstall;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.DesktopApp;

/// <summary>
/// The start the uninstaller makes with <see cref="EnglishRestoreQuestion.Argument"/> (spec 0022): Windows' own
/// message boxes around <see cref="EnglishRestoreQuestion"/>, with no window of the app, no update and no other
/// question.
/// </summary>
internal static class RestoreEnglishOnUninstall
{
    private const string Caption = "LOTRO po Polsku";

    /// <summary>The handlers answer at once, so the wait here never blocks.</summary>
    public static void Run()
    {
        using ServiceProvider serviceProvider = DesktopAppDependencyInjection.BuildServiceProvider();
        using IServiceScope scope = serviceProvider.CreateScope();
        scope.ServiceProvider.GetRequiredService<EnglishRestoreQuestion>()
            .RunAsync(
                text => NativeMessageBox.AskYesNo(text, Caption),
                text => NativeMessageBox.ShowWarning(text, Caption))
            .GetAwaiter().GetResult();
    }
}

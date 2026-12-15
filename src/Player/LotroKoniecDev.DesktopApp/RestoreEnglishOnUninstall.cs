using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Abstractions.Messaging;
using LotroKoniecDev.Application.Features.CleanStart;
using LotroKoniecDev.DesktopApp.Presentation.Settings;
using LotroKoniecDev.Domain.Core.BuildingBlocks;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Primitives.Constants;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.DesktopApp;

/// <summary>
/// The uninstaller's question „Przywrócić angielską wersję gry?” (spec 0022, owner decision of 2026-12-14). The
/// uninstaller starts the app with <see cref="Argument"/> after its own "remove?" confirmation and waits for it,
/// so this start only asks, acts and ends: no window of its own, no update, no other question. The uninstall goes
/// on whatever happens here.
/// </summary>
internal static class RestoreEnglishOnUninstall
{
    /// <summary>The installer's copy is <c>RestoreEnglishArgument</c> in <c>installer/LotroPoPolsku.iss</c>.</summary>
    internal const string Argument = "/restore-english";

    private const string Caption = "LOTRO po Polsku";

    private const string Question = "Przywrócić angielską wersję gry?";

    private const string Explanation =
        "„Tak” usuwa plik z polskimi tekstami gry. Launcher gry pobierze czysty, angielski plik przy następnym " +
        "uruchomieniu. „Nie” zostawia grę po polsku.";

    /// <summary>The handlers answer at once, so the waits here never block.</summary>
    public static void Run()
    {
        using ServiceProvider serviceProvider = DesktopAppDependencyInjection.BuildServiceProvider();
        using IServiceScope scope = serviceProvider.CreateScope();
        IServiceProvider services = scope.ServiceProvider;

        DesktopSettingsStore store = services.GetRequiredService<DesktopSettingsStore>();
        store.Load();
        if (store.Current.GameFolder is not { } folder)
        {
            return;
        }

        string datFilePath = Path.Combine(folder, DatFileConstants.DatFileName);
        DesktopPatchFiles files = services.GetRequiredService<IDesktopPatchWorkspace>().FilesFor(datFilePath);
        Result<bool> shouldAsk = services.GetRequiredService<IQueryHandler<FindEnglishRestoreQuery, Result<bool>>>()
            .Handle(new FindEnglishRestoreQuery(datFilePath, files), CancellationToken.None)
            .AsTask().GetAwaiter().GetResult();
        if (shouldAsk is not { IsSuccess: true, Value: true })
        {
            return;
        }

        bool restoreEnglish = NativeMessageBox.AskYesNo($"{Question}\n\nFolder gry: {folder}\n\n{Explanation}", Caption);
        Result<EnglishRestoreOutcome> outcome = services
            .GetRequiredService<ICommandHandler<RestoreEnglishCommand, Result<EnglishRestoreOutcome>>>()
            .Handle(new RestoreEnglishCommand(datFilePath, files, restoreEnglish), CancellationToken.None)
            .AsTask().GetAwaiter().GetResult();
        if (outcome.IsFailure)
        {
            NativeMessageBox.ShowWarning(FailureText(outcome.Error, folder), Caption);
        }
    }

    private static string FailureText(Error error, string folder) =>
        error.Code == DomainErrors.GameLaunch.AlreadyRunningCode
            ? "Gra albo jej launcher działa, więc program nie zmienił plików gry. Odinstalowanie trwa dalej."
            : $"Nie udało się zmienić plików gry w folderze {folder}. Odinstalowanie trwa dalej.";
}

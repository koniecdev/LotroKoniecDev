using System.Text.Json;
using LotroKoniecDev.Application;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Abstractions.DatFilesServices;
using LotroKoniecDev.Application.Abstractions.Messaging;
using LotroKoniecDev.Application.Features.AppUpdating;
using LotroKoniecDev.Application.Features.CleanStart;
using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.Application.Features.GameFolderAccess;
using LotroKoniecDev.Application.Features.GameLaunching;
using LotroKoniecDev.Application.Features.TranslationFileSyncing;
using LotroKoniecDev.Application.Features.UsageStatistics;
using LotroKoniecDev.DesktopApp.Presentation;
using LotroKoniecDev.DesktopApp.Presentation.Consent;
using LotroKoniecDev.DesktopApp.Presentation.ErrorReporting;
using LotroKoniecDev.DesktopApp.Presentation.Settings;
using LotroKoniecDev.DesktopApp.Presentation.Start;
using LotroKoniecDev.DesktopApp.Presentation.ViewModels;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Domain.Models;
using LotroKoniecDev.Primitives.Constants;
using LotroKoniecDev.Primitives.Enums;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Time.Testing;

namespace LotroKoniecDev.DesktopApp.Tests.Unit.Shared;

/// <summary>
/// The view models over in-memory settings, files and dialogs, with their handlers stubbed.
/// <see cref="WithASavedGame"/> is the default for window tests: a saved folder that holds the game, so
/// an opened window shows no first-run panel and starts no search. „Graj” succeeds by default:
/// the download is current, the app may write to the game file, and the launch writes nothing and starts
/// the launcher. The game file is there, nothing is set aside, and no clean start is due. Every view model one
/// builder makes shares its busy gate, its progress bar and its clean start requests, as in the app.
/// </summary>
internal sealed class ViewModelBuilder
{
    public const string LogText = "a line of the log\n";

    /// <summary>A line Inno Setup writes when a file it must replace is in use.</summary>
    public const string InstallerLogText = "2026-12-20 21:05:30.351   DeleteFile: The existing file appears to be in use (32). Retrying.\r\n";

    public static readonly string SavedGameFolder = Rooted("Games", "LOTRO");

    public static readonly string SavedDatFilePath = Path.Combine(SavedGameFolder, DatFileConstants.DatFileName);

    public static readonly string DownloadedTranslationFilePath = Rooted("App", "data", "download", "polish.txt");

    public static readonly string WorkingTranslationFilePath = Rooted("App", "data", "games", "0123456789abcdef", "polish.txt");

    public static readonly string GameVersionFilePath = Rooted("App", "data", "games", "0123456789abcdef", "last_known_game_version.txt");

    public static readonly DesktopPatchFiles GameFiles = new(WorkingTranslationFilePath, GameVersionFilePath);

    /// <summary>The game folder as the app finds it before any clean start.</summary>
    public static readonly CleanStartFileState GameFileOnly = new(
        HasGameFile: true,
        HasSetAside: false,
        HasLauncher: true,
        GameFileLength: 100,
        GameFileRecordedLength: 100,
        SetAsideLength: 0,
        IsGameFileInUse: false);

    public static readonly string LogFolder = Rooted("App", "data");

    public static readonly string InstallerLogFolder = Rooted("App", "updates");

    public InMemorySettingsFile SettingsFile { get; } = new();

    public InMemoryConsentFile ConsentFile { get; } = new();

    public InMemoryFileProbe Files { get; } = new();

    public IDatFileLocator Locator { get; } = Substitute.For<IDatFileLocator>();

    public IPathPicker Picker { get; } = Substitute.For<IPathPicker>();

    public OperationGate Gate { get; } = new();

    public ProgressBarViewModel Progress { get; } = new();

    public ICommandHandler<SyncTranslationFileCommand, Result<TranslationFileSyncResponse>> SyncHandler { get; } =
        Substitute.For<ICommandHandler<SyncTranslationFileCommand, Result<TranslationFileSyncResponse>>>();

    public ICommandHandler<GameLaunchingCommand, Result<GameLaunchingResponse>> LaunchHandler { get; } =
        Substitute.For<ICommandHandler<GameLaunchingCommand, Result<GameLaunchingResponse>>>();

    public IQueryHandler<CheckGameFolderAccessQuery, Result<GameFolderAccessResponse>> CheckAccessHandler { get; } =
        Substitute.For<IQueryHandler<CheckGameFolderAccessQuery, Result<GameFolderAccessResponse>>>();

    public ICommandHandler<GrantGameFolderAccessCommand, Result<GameFolderGrantOutcome>> GrantAccessHandler { get; } =
        Substitute.For<ICommandHandler<GrantGameFolderAccessCommand, Result<GameFolderGrantOutcome>>>();

    public ICommandHandler<SettleCleanStartCommand, Result<CleanStartSettlement>> SettleHandler { get; } =
        Substitute.For<ICommandHandler<SettleCleanStartCommand, Result<CleanStartSettlement>>>();

    public ICommandHandler<StartLauncherCommand, Result> StartLauncherHandler { get; } =
        Substitute.For<ICommandHandler<StartLauncherCommand, Result>>();

    public IDesktopPatchWorkspace Workspace { get; } = Substitute.For<IDesktopPatchWorkspace>();

    public ICleanStartFiles CleanStartFiles { get; } = Substitute.For<ICleanStartFiles>();

    public IGameProcessDetector ProcessDetector { get; } = Substitute.For<IGameProcessDetector>();

    public IWriteAccessChecker WriteAccessChecker { get; } = Substitute.For<IWriteAccessChecker>();

    public ISessionEndHold SessionEndHold { get; } = Substitute.For<ISessionEndHold>();

    public ICommandHandler<SendErrorReportCommand, Result> SendReportHandler { get; } =
        Substitute.For<ICommandHandler<SendErrorReportCommand, Result>>();

    public ICommandHandler<SendUsageSessionCommand, Result> SendSessionHandler { get; } =
        Substitute.For<ICommandHandler<SendUsageSessionCommand, Result>>();

    public InMemoryUsageSessionStore UsageSessions { get; } = new();

    public IDesktopLogReader LogReader { get; } = Substitute.For<IDesktopLogReader>();

    public IDesktopLogReader InstallerLogReader { get; } = Substitute.For<IDesktopLogReader>();

    public IExplorer Explorer { get; } = Substitute.For<IExplorer>();

    public ITextClipboard Clipboard { get; } = Substitute.For<ITextClipboard>();

    /// <summary>„Graj” alone reads it. It stands still, so a slow computer never shows the text of a slow download (#1381).</summary>
    public FakeTimeProvider Clock { get; } = new();

    /// <summary>Every session update that went out.</summary>
    public IReadOnlyList<UsageSessionUpdate> SentSessions => SendSessionHandler.ReceivedCalls()
        .Select(call => call.GetArguments()[0])
        .OfType<SendUsageSessionCommand>()
        .Select(command => command.Update)
        .ToList();

    /// <summary>The payload of every send the player started.</summary>
    public IReadOnlyList<ErrorReportPayload> SentReports => SendReportHandler.ReceivedCalls()
        .Select(call => call.GetArguments()[0])
        .OfType<SendErrorReportCommand>()
        .Select(command => command.Payload)
        .ToList();

    public ILogger<PatchAndPlayViewModel> PatchAndPlayLogger { get; set; } = NullLogger<PatchAndPlayViewModel>.Instance;

    public ILogger<GameFolderViewModel> GameFolderLogger { get; set; } = NullLogger<GameFolderViewModel>.Instance;

    public ILogger<ErrorReportViewModel> ErrorReportLogger { get; set; } = NullLogger<ErrorReportViewModel>.Instance;

    public ILogger<SettingsViewModel> SettingsLogger { get; set; } = NullLogger<SettingsViewModel>.Instance;

    public DesktopSettingsStore Store =>
        field ??= new DesktopSettingsStore(SettingsFile, Files, NullLogger<DesktopSettingsStore>.Instance);

    public CleanStartRequests CleanStarts => field ??= new CleanStartRequests(CleanStartFiles, Workspace, Files);

    /// <summary>Loaded at its first use, as the start of the app loads it.</summary>
    public ConsentStore Consent
    {
        get
        {
            if (field is null)
            {
                field = new ConsentStore(ConsentFile, TimeProvider.System, NullLogger<ConsentStore>.Instance);
                field.Load();
            }

            return field;
        }
    }

    public UsageStatisticsSession Statistics =>
        field ??= new UsageStatisticsSession(
            Consent,
            new UsageSessionTracker(UsageSessions, SendSessionHandler, TimeProvider.System, NullLogger<UsageSessionTracker>.Instance),
            new InstalledAppVersion("0.2.0"),
            NullLogger<UsageStatisticsSession>.Instance);

    public static string Rooted(params string[] parts) =>
        Path.Combine([Path.GetPathRoot(Path.GetTempPath())!, .. parts]);

    public static string SettingsJson(string? gameFolder = null, string? translationFile = null, bool? translationEnabled = null)
    {
        Dictionary<string, object?> document = new()
        {
            ["gameFolder"] = gameFolder,
            ["translationFile"] = translationFile,
            ["translationEnabled"] = translationEnabled
        };
        return JsonSerializer.Serialize(document);
    }

    /// <summary>A consent file as the app writes it, for the current texts unless given.</summary>
    public static string ConsentJson(bool crashReports, bool usageStatistics, int textVersion = ConsentTexts.Version)
    {
        const string at = "2026-12-14T10:00:00+00:00";
        Dictionary<string, object?> document = new()
        {
            ["textVersion"] = textVersion,
            ["askedAt"] = at,
            ["crashReports"] = new Dictionary<string, object?> { ["allowed"] = crashReports, ["changedAt"] = at },
            ["usageStatistics"] = new Dictionary<string, object?> { ["allowed"] = usageStatistics, ["changedAt"] = at }
        };
        return JsonSerializer.Serialize(document);
    }

    public static DatFileLocation Location(string folder, DatFileSource source) =>
        new(Path.Combine(folder, DatFileConstants.DatFileName), source, "an English name the player never sees");

    /// <summary>Each location's folder holds the game, as the real locator only reports files it found.</summary>
    public ViewModelBuilder Locating(params DatFileLocation[] locations)
    {
        foreach (DatFileLocation location in locations)
        {
            Files.Add(location.Path);
        }

        Locator.LocateAll(Arg.Any<Action<string>?>()).Returns(Result.Success<IReadOnlyList<DatFileLocation>>(locations));
        return this;
    }

    /// <summary>The download goes on until the app cancels it. The wait has a maximum length, so a cancel that never comes fails the test.</summary>
    public ViewModelBuilder DownloadingUntilCancelled()
    {
        SyncHandler.Handle(Arg.Any<SyncTranslationFileCommand>(), Arg.Any<CancellationToken>())
            .Returns(call => new ValueTask<Result<TranslationFileSyncResponse>>(DownloadAsync(call.Arg<CancellationToken>())));
        return this;

        static async Task<Result<TranslationFileSyncResponse>> DownloadAsync(CancellationToken cancellationToken)
        {
            await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
            throw new InvalidOperationException("The download was never cancelled.");
        }
    }

    public ViewModelBuilder PickingFolder(string? folder)
    {
        Picker.PickGameFolderAsync().Returns(folder);
        return this;
    }

    public GameFolderViewModel GameFolder() =>
        new(Locator, Store, Picker, Gate, ErrorReport(), GameFolderLogger);

    public SettingsViewModel Settings() =>
        new(Store, Consent, Picker, Explorer, Gate, CleanStarts, ErrorReport(), SettingsLogger);

    public ConsentViewModel ConsentQuestion() => new(Consent, Explorer, ErrorReport());

    /// <summary>A new one for every view model, as in the app. They share the stubs of this builder.</summary>
    public ErrorReportViewModel ErrorReport() =>
        new(
            SendReportHandler,
            new ErrorReportBuilder(new ErrorReportScrubber(new ComputerNames("Łukasz", @"C:\Users\Łukasz", "SALON-PC", "salon-pc"))),
            new ErrorReportLogSources(LogReader, InstallerLogReader),
            new InstalledAppVersion("0.2.0"),
            Explorer,
            Clipboard,
            ErrorReportLogger);

    public PatchAndPlayViewModel PatchAndPlay(GameFolderViewModel gameFolder) =>
        new(
            SyncHandler,
            LaunchHandler,
            CheckAccessHandler,
            GrantAccessHandler,
            SettleHandler,
            StartLauncherHandler,
            Workspace,
            CleanStartFiles,
            ProcessDetector,
            WriteAccessChecker,
            Store,
            gameFolder,
            CleanStarts,
            Gate,
            Progress,
            SessionEndHold,
            ErrorReport(),
            Clock,
            PatchAndPlayLogger);

    public MainWindowViewModel MainWindow()
    {
        GameFolderViewModel gameFolder = GameFolder();
        return new MainWindowViewModel(Progress, gameFolder, Settings(), PatchAndPlay(gameFolder), ErrorReport(), ErrorReport());
    }

    /// <summary>A start window whose install, unless given, ends with an error the installer reports.</summary>
    public static StartWindowViewModel StartWindow(
        IQueryHandler<CheckForAppUpdateQuery, Result<AppUpdateCheckResponse>> checkHandler,
        ICommandHandler<InstallAppUpdateCommand, Result>? installHandler = null,
        string installedVersion = "0.2.0",
        ProgressBarViewModel? progress = null) =>
        new(
            checkHandler,
            installHandler ?? InstallAnswering(Result.Failure(DomainErrors.AppUpdate.InstallerFailed(1))),
            new InstalledAppVersion(installedVersion),
            progress ?? new ProgressBarViewModel(),
            NullLogger<StartWindowViewModel>.Instance);

    public static ICommandHandler<InstallAppUpdateCommand, Result> InstallAnswering(Result result)
    {
        ICommandHandler<InstallAppUpdateCommand, Result> handler = Substitute.For<ICommandHandler<InstallAppUpdateCommand, Result>>();
        handler.Handle(Arg.Any<InstallAppUpdateCommand>(), Arg.Any<CancellationToken>()).Returns(result);
        return handler;
    }

    /// <summary>
    /// An install that reports <paramref name="stages"/> on the handler's own thread, then answers only
    /// when the test completes <paramref name="answer"/>.
    /// </summary>
    public static ICommandHandler<InstallAppUpdateCommand, Result> InstallAnsweringWhen(
        Task<Result> answer, params AppUpdateStage[] stages)
    {
        ICommandHandler<InstallAppUpdateCommand, Result> handler = Substitute.For<ICommandHandler<InstallAppUpdateCommand, Result>>();
        handler.Handle(Arg.Any<InstallAppUpdateCommand>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                foreach (AppUpdateStage stage in stages)
                {
                    call.Arg<InstallAppUpdateCommand>().Stage?.Report(stage);
                }

                return new ValueTask<Result>(answer);
            });
        return handler;
    }

    public static IQueryHandler<CheckForAppUpdateQuery, Result<AppUpdateCheckResponse>> CheckAnswering(
        AppUpdateCheckResponse response)
    {
        IQueryHandler<CheckForAppUpdateQuery, Result<AppUpdateCheckResponse>> handler =
            Substitute.For<IQueryHandler<CheckForAppUpdateQuery, Result<AppUpdateCheckResponse>>>();
        handler.Handle(Arg.Any<CheckForAppUpdateQuery>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(response));
        return handler;
    }

    /// <summary>A check that answers only when the test completes <paramref name="answer"/>.</summary>
    public static IQueryHandler<CheckForAppUpdateQuery, Result<AppUpdateCheckResponse>> CheckAnsweringWhen(
        Task<Result<AppUpdateCheckResponse>> answer)
    {
        IQueryHandler<CheckForAppUpdateQuery, Result<AppUpdateCheckResponse>> handler =
            Substitute.For<IQueryHandler<CheckForAppUpdateQuery, Result<AppUpdateCheckResponse>>>();
        handler.Handle(Arg.Any<CheckForAppUpdateQuery>(), Arg.Any<CancellationToken>())
            .Returns(_ => new ValueTask<Result<AppUpdateCheckResponse>>(answer));
        return handler;
    }

    public static IQueryHandler<CheckForAppUpdateQuery, Result<AppUpdateCheckResponse>> DevelopmentBuildCheck() =>
        CheckAnswering(AppUpdateCheckResponse.DevelopmentBuild());

    public static ViewModelBuilder WithASavedGame()
    {
        ViewModelBuilder builder = new();
        builder.Files.AddGame(SavedGameFolder);
        builder.SettingsFile.Contents = SettingsJson(gameFolder: SavedGameFolder);
        return builder;
    }

    public ViewModelBuilder()
    {
        LogReader.LogFolder.Returns(LogFolder);

        // Only for the length the log has now: a report that asks for another one gets no lines, as from the real reader.
        LogReader.ReadLength().Returns(LogText.Length);
        LogReader.ReadTail(LogText.Length).Returns(LogText);
        InstallerLogReader.LogFolder.Returns(InstallerLogFolder);
        InstallerLogReader.ReadLength().Returns(InstallerLogText.Length);
        InstallerLogReader.ReadTail(InstallerLogText.Length).Returns(InstallerLogText);
        Explorer.Open(Arg.Any<string>()).Returns(true);
        Clipboard.SetTextAsync(Arg.Any<string>()).Returns(true);
        SendReportHandler.Handle(Arg.Any<SendErrorReportCommand>(), Arg.Any<CancellationToken>()).Returns(Result.Success());
        SendSessionHandler.Handle(Arg.Any<SendUsageSessionCommand>(), Arg.Any<CancellationToken>()).Returns(Result.Success());

        Locator.LocateAll(Arg.Any<Action<string>?>())
            .Returns(Result.Failure<IReadOnlyList<DatFileLocation>>(DomainErrors.DatFileLocation.NoneFound));

        Workspace.DownloadedTranslationFilePath.Returns(DownloadedTranslationFilePath);
        Workspace.FilesFor(Arg.Any<string>()).Returns(GameFiles);
        Workspace.UseTranslationFile(Arg.Any<string>(), Arg.Any<DesktopPatchFiles>()).Returns(Result.Success());
        SyncHandler.Handle(Arg.Any<SyncTranslationFileCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(new TranslationFileSyncResponse(TranslationFileSyncOutcome.UpToDate, null)));
        LaunchHandler.Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(new GameLaunchingResponse(null, false, 0)));
        CheckAccessHandler.Handle(Arg.Any<CheckGameFolderAccessQuery>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(GameFolderAccessResponse.NotNeeded));
        GrantAccessHandler.Handle(Arg.Any<GrantGameFolderAccessCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(GameFolderGrantOutcome.Granted));
        SettleHandler.Handle(Arg.Any<SettleCleanStartCommand>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(CleanStartSettlement.NothingSetAside));
        StartLauncherHandler.Handle(Arg.Any<StartLauncherCommand>(), Arg.Any<CancellationToken>()).Returns(Result.Success());
        CleanStartFiles.Inspect(Arg.Any<string>()).Returns(GameFileOnly);
        CleanStartFiles.ReadMarks(Arg.Any<DesktopPatchFiles>()).Returns(new CleanStartMarks(IsRequested: false, IsClean: false));
        CleanStartFiles.SetAside(Arg.Any<string>()).Returns(Result.Success());
        CleanStartFiles.RequestCleanStart(Arg.Any<DesktopPatchFiles>()).Returns(Result.Success());
        CleanStartFiles.WithdrawCleanStart(Arg.Any<DesktopPatchFiles>()).Returns(Result.Success());
        CleanStartFiles.ForgetCleanGameFile(Arg.Any<DesktopPatchFiles>()).Returns(Result.Success());
    }
}

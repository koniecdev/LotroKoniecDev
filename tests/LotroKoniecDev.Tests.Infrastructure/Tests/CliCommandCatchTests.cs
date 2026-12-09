using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Abstractions.DatFilesServices;
using LotroKoniecDev.Application.Abstractions.Messaging;
using LotroKoniecDev.Application.Features.Exporting;
using LotroKoniecDev.Application.Features.GameLaunching;
using LotroKoniecDev.Application.Features.Patching;
using LotroKoniecDev.Application.Features.PreflightChecking;
using LotroKoniecDev.Application.Features.TranslationFileSyncing;
using LotroKoniecDev.Cli;
using LotroKoniecDev.Cli.Commands;
using LotroKoniecDev.Domain.Core.BuildingBlocks;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Domain.Models;
using LotroKoniecDev.Tests.Shared;
using Microsoft.Extensions.Logging;
using NSubstitute;
using Spectre.Console.Cli;

namespace LotroKoniecDev.Tests.Infrastructure.Tests;

/// <summary>
/// The catch of each CLI command writes the exception to patcher.log and keeps its exit code (#1672).
/// The commands' ports are stand-ins; the reporter is the real one, so the line is what reaches the log.
/// </summary>
public sealed class CliCommandCatchTests : IDisposable
{
    private static readonly string DatFilePath = Path.Combine(Path.GetTempPath(), "lotro", "client_local_English.dat");

    private readonly CapturingLoggerFactory _loggerFactory = new();
    private readonly InvalidOperationException _bug = new("a bug in a handler");
    private readonly IDatPathResolver _datPathResolver = Substitute.For<IDatPathResolver>();
    private readonly IFileProvider _fileProvider = Substitute.For<IFileProvider>();
    private readonly IBackupManager _backupManager = Substitute.For<IBackupManager>();
    private readonly ConsoleStatusReporter _reporter;

    [Fact]
    public async Task Export_TheHandlerThrows_ExitsWithOperationFailed()
    {
        // Act
        int exitCode = await ThrowingExport().ExecuteAsync(Context("export"), new ExportCommand.Settings(), CancellationToken.None);

        // Assert
        exitCode.ShouldBe(ExitCodes.OperationFailed);
    }

    [Fact]
    public async Task Export_TheHandlerThrows_WritesAnErrorLineWithTheException()
    {
        // Act
        await ThrowingExport().ExecuteAsync(Context("export"), new ExportCommand.Settings(), CancellationToken.None);

        // Assert
        _loggerFactory.Entries.Where(entry => entry.Exception == _bug).ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Error);
    }

    [Fact]
    public async Task Patch_TheHandlerThrows_ExitsWithOperationFailed()
    {
        // Act
        int exitCode = await ThrowingPatch().ExecuteAsync(Context("patch"), PatchSettings(), CancellationToken.None);

        // Assert
        exitCode.ShouldBe(ExitCodes.OperationFailed);
    }

    [Fact]
    public async Task Patch_TheHandlerThrows_WritesAnErrorLineWithTheException()
    {
        // Act
        await ThrowingPatch().ExecuteAsync(Context("patch"), PatchSettings(), CancellationToken.None);

        // Assert
        _loggerFactory.Entries.Where(entry => entry.Exception == _bug).ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Error);
    }

    [Fact]
    public async Task Patch_TheHandlerThrows_WritesTheLineBeforeItRestoresTheBackup()
    {
        // Arrange: a restore that fails too must not be the only trace of what went wrong.
        int linesAtRestore = -1;
        _backupManager.When(manager => manager.Restore(DatFilePath)).Do(_ => linesAtRestore = _loggerFactory.Entries.Count);

        // Act
        await ThrowingPatch().ExecuteAsync(Context("patch"), PatchSettings(), CancellationToken.None);

        // Assert
        linesAtRestore.ShouldBe(1);
    }

    [Fact]
    public async Task Launch_TheHandlerThrows_ExitsWithOperationFailed()
    {
        // Act
        int exitCode = await ThrowingLaunch().ExecuteAsync(Context("launch"), LaunchSettings(), CancellationToken.None);

        // Assert
        exitCode.ShouldBe(ExitCodes.OperationFailed);
    }

    [Fact]
    public async Task Launch_TheHandlerThrows_WritesAnErrorLineWithTheException()
    {
        // Act
        await ThrowingLaunch().ExecuteAsync(Context("launch"), LaunchSettings(), CancellationToken.None);

        // Assert
        _loggerFactory.Entries.Where(entry => entry.Exception == _bug).ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Error);
    }

    public void Dispose()
    {
        _loggerFactory.Dispose();
    }

    public CliCommandCatchTests()
    {
        _reporter = new ConsoleStatusReporter(new Logger<ConsoleStatusReporter>(_loggerFactory));
        _datPathResolver.Resolve(Arg.Any<string?>()).Returns(DatFilePath);
        _fileProvider.Exists(Arg.Any<string?>()).Returns(true);
        _backupManager.Create(DatFilePath).Returns(Result.Success());
    }

    private static CommandContext Context(string name) =>
        new([], Substitute.For<IRemainingArguments>(), name, null);

    private static PatchCommand.Settings PatchSettings() => new() { TranslationName = "polish" };

    private static LaunchCommand.Settings LaunchSettings() => new() { TranslationName = "polish", SkipSync = true };

    private ExportCommand ThrowingExport()
    {
        IQueryHandler<ExportTextsQuery, Result<ExportSummaryResponse>> handler =
            Substitute.For<IQueryHandler<ExportTextsQuery, Result<ExportSummaryResponse>>>();
        handler.Handle(Arg.Any<ExportTextsQuery>(), Arg.Any<CancellationToken>())
            .Returns<ValueTask<Result<ExportSummaryResponse>>>(_ => throw _bug);
        return new ExportCommand(handler, _datPathResolver, _reporter);
    }

    private PatchCommand ThrowingPatch()
    {
        IQueryHandler<PreflightCheckQuery, Result<PreflightReportResponse>> preflight =
            Substitute.For<IQueryHandler<PreflightCheckQuery, Result<PreflightReportResponse>>>();
        preflight.Handle(Arg.Any<PreflightCheckQuery>(), Arg.Any<CancellationToken>())
            .Returns(Result.Success(new PreflightReportResponse(IsGameRunning: false, HasWriteAccess: true, GameUpdateCheckResult: null)));
        ICommandHandler<ApplyPatchCommand, Result<PatchSummaryResponse>> applyPatch =
            Substitute.For<ICommandHandler<ApplyPatchCommand, Result<PatchSummaryResponse>>>();
        applyPatch.Handle(Arg.Any<ApplyPatchCommand>(), Arg.Any<CancellationToken>())
            .Returns<ValueTask<Result<PatchSummaryResponse>>>(_ => throw _bug);
        IDatVersionReader versionReader = Substitute.For<IDatVersionReader>();
        versionReader.ReadVersion(Arg.Any<string>())
            .Returns(Result.Failure<DatVersionInfo>(Error.Failure("Test.NoVersion", "not read in this test")));

        return new PatchCommand(
            preflight,
            applyPatch,
            _backupManager,
            _fileProvider,
            _reporter,
            _datPathResolver,
            versionReader,
            Substitute.For<IVersionBaselineService>());
    }

    private LaunchCommand ThrowingLaunch()
    {
        ICommandHandler<GameLaunchingCommand, Result<GameLaunchingResponse>> launch =
            Substitute.For<ICommandHandler<GameLaunchingCommand, Result<GameLaunchingResponse>>>();
        launch.Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>())
            .Returns<ValueTask<Result<GameLaunchingResponse>>>(_ => throw _bug);

        return new LaunchCommand(
            launch,
            Substitute.For<ICommandHandler<SyncTranslationFileCommand, Result<TranslationFileSyncResponse>>>(),
            _fileProvider,
            _reporter,
            _datPathResolver);
    }
}

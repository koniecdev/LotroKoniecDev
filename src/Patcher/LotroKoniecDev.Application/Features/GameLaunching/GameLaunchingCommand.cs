using LotroKoniecDev.Application.Abstractions.Messaging;

namespace LotroKoniecDev.Application.Features.GameLaunching;

/// <param name="Progress">
/// Where the write reports how far it is. The caller passes it, and the handler never takes the
/// host's progress port from DI: the CLI's port prints a line per report, and <c>launch</c> prints
/// none (ADR-0033, amendment of 2026-12-07).
/// </param>
public sealed record GameLaunchingCommand(
    string DatFilePath,
    string GameVersionFilePath,
    string TranslationFilePath,
    IProgress<OperationProgress>? Progress = null) : ICommand<Result<GameLaunchingResponse>>;

using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Abstractions.Messaging;

namespace LotroKoniecDev.Application.Features.CleanStart;

/// <param name="RestoreEnglish">The player's answer to the uninstaller's question.</param>
public sealed record RestoreEnglishCommand(string DatFilePath, DesktopPatchFiles Files, bool RestoreEnglish)
    : ICommand<Result<EnglishRestoreOutcome>>;

using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Abstractions.Messaging;

namespace LotroKoniecDev.Application.Features.CleanStart;

/// <summary>The uninstaller's „Tak” (spec 0022): the game file of ours goes, so the launcher makes a clean English one.</summary>
public sealed record RestoreEnglishCommand(string DatFilePath, DesktopPatchFiles Files) : ICommand<Result>;

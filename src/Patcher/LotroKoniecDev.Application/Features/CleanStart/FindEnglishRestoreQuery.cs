using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Abstractions.Messaging;

namespace LotroKoniecDev.Application.Features.CleanStart;

/// <summary>Whether the uninstaller asks „Przywrócić angielską wersję gry?” (spec 0022).</summary>
public sealed record FindEnglishRestoreQuery(string DatFilePath, DesktopPatchFiles Files) : IQuery<Result<bool>>;

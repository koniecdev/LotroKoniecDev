using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Abstractions.Messaging;

namespace LotroKoniecDev.Application.Features.CleanStart;

/// <param name="Files">The game's patch state, which a good new file clears.</param>
public sealed record SettleCleanStartCommand(string DatFilePath, DesktopPatchFiles Files)
    : ICommand<Result<CleanStartSettlement>>;

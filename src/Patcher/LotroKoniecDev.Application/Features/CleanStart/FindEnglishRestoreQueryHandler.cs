using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Abstractions.Messaging;
using LotroKoniecDev.Domain.Core.BuildingBlocks;

namespace LotroKoniecDev.Application.Features.CleanStart;

/// <summary>
/// The uninstaller asks only about a game folder that holds the launcher and a game file of ours (spec 0022).
/// A game file marked as the launcher's clean one needs nothing: a file left set aside next to it only waits for
/// a delete that failed once.
/// </summary>
internal sealed class FindEnglishRestoreQueryHandler : IQueryHandler<FindEnglishRestoreQuery, Result<bool>>
{
    private readonly ICleanStartFiles _files;

    public ValueTask<Result<bool>> Handle(FindEnglishRestoreQuery query, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        if (string.IsNullOrWhiteSpace(query.DatFilePath) || query.Files is null)
        {
            return new ValueTask<Result<bool>>(Result.Failure<bool>(
                Error.Validation($"{nameof(FindEnglishRestoreQuery)}.Validation", "DatFilePath and Files must be given.")));
        }

        return new ValueTask<Result<bool>>(Result.Success(ShouldAsk(query)));
    }

    public FindEnglishRestoreQueryHandler(ICleanStartFiles files)
    {
        _files = files;
    }

    private bool ShouldAsk(FindEnglishRestoreQuery query)
    {
        CleanStartFileState state = _files.Inspect(query.DatFilePath);
        return state is { HasLauncher: true } and ({ HasGameFile: true } or { HasSetAside: true })
            && !_files.ReadMarks(query.Files).IsClean;
    }
}

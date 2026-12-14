using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Features.UsageStatistics;
using LotroKoniecDev.Domain.Core.BuildingBlocks;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;

namespace LotroKoniecDev.Tests.Unit.Shared;

/// <summary><c>session.json</c> with no disk. Set a failure to make a read, write or delete fail as the real store does.</summary>
internal sealed class InMemoryUsageSessionStore : IUsageSessionStore
{
    public UsageSessionRecord? Record { get; set; }

    public bool IsUnreadable { get; set; }

    public bool WriteFails { get; set; }

    /// <summary>Another program holds the file, so the delete fails and the file stays.</summary>
    public bool DeleteFails { get; set; }

    public int WriteCount { get; private set; }

    public int DeleteCount { get; private set; }

    public Result<UsageSessionRecord?> Read() =>
        IsUnreadable
            ? Result.Failure<UsageSessionRecord?>(Failure())
            : Result.Success(Record);

    public Result Write(UsageSessionRecord record)
    {
        WriteCount++;
        if (WriteFails)
        {
            return Result.Failure(Failure());
        }

        Record = record;
        IsUnreadable = false;
        return Result.Success();
    }

    public Result Delete()
    {
        DeleteCount++;
        if (DeleteFails)
        {
            return Result.Failure(Failure());
        }

        Record = null;
        IsUnreadable = false;
        return Result.Success();
    }

    private static Error Failure() => DomainErrors.ErrorReport.FileSystemError("session.json", "the disk refused");
}

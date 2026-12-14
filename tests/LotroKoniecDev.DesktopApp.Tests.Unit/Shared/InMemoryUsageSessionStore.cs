using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Features.UsageStatistics;
using LotroKoniecDev.Domain.Core.Monads;

namespace LotroKoniecDev.DesktopApp.Tests.Unit.Shared;

/// <summary><c>session.json</c> with no disk. It counts every touch, so a test can prove that nothing read or wrote it.</summary>
internal sealed class InMemoryUsageSessionStore : IUsageSessionStore
{
    public UsageSessionRecord? Record { get; set; }

    public int ReadCount { get; private set; }

    public int WriteCount { get; private set; }

    public int DeleteCount { get; private set; }

    public Result<UsageSessionRecord?> Read()
    {
        ReadCount++;
        return Result.Success(Record);
    }

    public Result Write(UsageSessionRecord record)
    {
        WriteCount++;
        Record = record;
        return Result.Success();
    }

    public Result Delete()
    {
        DeleteCount++;
        Record = null;
        return Result.Success();
    }
}

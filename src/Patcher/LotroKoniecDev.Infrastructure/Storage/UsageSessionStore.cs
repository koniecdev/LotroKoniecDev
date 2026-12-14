using System.Text.Json;
using System.Text.Json.Serialization;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Features.UsageStatistics;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;

namespace LotroKoniecDev.Infrastructure.Storage;

/// <summary>
/// <c>session.json</c> in the desktop app's data folder (spec 0021). Any program of the player can change it, so a
/// file with a missing or unknown value reads as broken, never as half a record (ADR-0067 §7).
/// </summary>
public sealed class UsageSessionStore : IUsageSessionStore
{
    public const string FileName = "session.json";

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true,
        Converters = { new JsonStringEnumConverter<UsageSessionStatus>(JsonNamingPolicy.CamelCase, allowIntegerValues: false) }
    };

    private readonly string _path;

    public Result<UsageSessionRecord?> Read()
    {
        string json;
        try
        {
            if (!File.Exists(_path))
            {
                return Result.Success<UsageSessionRecord?>(null);
            }

            json = File.ReadAllText(_path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result.Failure<UsageSessionRecord?>(DomainErrors.ErrorReport.FileSystemError(_path, ex.Message));
        }

        try
        {
            return JsonSerializer.Deserialize<UsageSessionRecord>(json, JsonOptions) is { } record && IsWhole(record)
                ? Result.Success<UsageSessionRecord?>(record)
                : Result.Failure<UsageSessionRecord?>(DomainErrors.ErrorReport.FileSystemError(_path, "The file holds no whole record."));
        }
        catch (JsonException ex)
        {
            return Result.Failure<UsageSessionRecord?>(DomainErrors.ErrorReport.FileSystemError(_path, ex.Message));
        }
    }

    /// <summary>A new file next to it, moved over the old one, so a crash during the write never leaves half a file.</summary>
    public Result Write(UsageSessionRecord record)
    {
        ArgumentNullException.ThrowIfNull(record);

        string temporaryPath = $"{_path}.{Path.GetRandomFileName()}";
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(temporaryPath, JsonSerializer.Serialize(record, JsonOptions));
            File.Move(temporaryPath, _path, overwrite: true);
            return Result.Success();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            TryDelete(temporaryPath);
            return Result.Failure(DomainErrors.ErrorReport.FileSystemError(_path, ex.Message));
        }
    }

    /// <summary>Also removes what a write killed halfway left next to it: that file holds the installation id too.</summary>
    public Result Delete()
    {
        try
        {
            // A folder that is not there makes File.Delete throw, and then there is nothing to delete.
            if (File.Exists(_path))
            {
                File.Delete(_path);
            }

            string folder = Path.GetDirectoryName(_path)!;
            if (Directory.Exists(folder))
            {
                foreach (string leftover in Directory.EnumerateFiles(folder, $"{FileName}.*"))
                {
                    File.Delete(leftover);
                }
            }

            return File.Exists(_path)
                ? Result.Failure(DomainErrors.ErrorReport.FileSystemError(_path, "The file is still there."))
                : Result.Success();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return Result.Failure(DomainErrors.ErrorReport.FileSystemError(_path, ex.Message));
        }
    }

    /// <param name="folder">The desktop app's data folder.</param>
    public UsageSessionStore(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);

        _path = Path.Combine(Path.GetFullPath(folder), FileName);
    }

    /// <summary>The serializer does not check the items of a list or an empty id, so a value only a hand edit can make is checked here.</summary>
    private static bool IsWhole(UsageSessionRecord record) =>
        !string.IsNullOrWhiteSpace(record.AppVersion)
        && record.InstallationId != Guid.Empty
        && (record.Current is not { } current || current.SessionId != Guid.Empty)
        && record.Pending.All(update =>
            update is not null
            && update.SessionId != Guid.Empty
            && update.InstallationId != Guid.Empty
            && !string.IsNullOrWhiteSpace(update.AppVersion));

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // The write already failed, and that is the error the caller reports.
        }
    }
}

using System.Text.Json;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;

namespace LotroKoniecDev.Infrastructure.Storage;

/// <summary>The crash marker in the desktop app's data folder (spec 0020).</summary>
public sealed class CrashReportStore : ICrashReportStore
{
    public const string FileName = "crash-report.json";

    /// <summary>A file cut off in the middle, or one with a missing value, reads as broken and not as half a report.</summary>
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        RespectNullableAnnotations = true,
        RespectRequiredConstructorParameters = true
    };

    private readonly string _path;

    public Result Write(CrashReport report)
    {
        ArgumentNullException.ThrowIfNull(report);

        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_path)!);
            File.WriteAllText(_path, JsonSerializer.Serialize(report, JsonOptions));
            return Result.Success();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // The last one is an exception with dozens of others nested in it, which is too deep for the serializer.
            return Result.Failure(DomainErrors.ErrorReport.FileSystemError(_path, ex.Message));
        }
    }

    public TakenCrashReport? Take()
    {
        string? json;
        try
        {
            if (!File.Exists(_path))
            {
                return null;
            }

            json = File.ReadAllText(_path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            json = null;
        }

        return new TakenCrashReport(json is null ? null : Parse(json), TryDelete());
    }

    /// <param name="folder">The desktop app's data folder.</param>
    public CrashReportStore(string folder)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(folder);

        _path = Path.Combine(Path.GetFullPath(folder), FileName);
    }

    private static CrashReport? Parse(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<CrashReport>(json, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private bool TryDelete()
    {
        try
        {
            File.Delete(_path);
            return !File.Exists(_path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }
}

using LotroKoniecDev.Application.Features.ErrorReporting;

namespace LotroKoniecDev.Application.Abstractions;

/// <summary>The one file a crash leaves for the next start (spec 0020, "The crash marker and the question").</summary>
public interface ICrashReportStore
{
    /// <summary>A new crash replaces the one before it.</summary>
    Result Write(CrashReport report);

    /// <summary>Reads the file and deletes it, so the app asks at most once. <c>null</c> when there is none.</summary>
    TakenCrashReport? Take();
}

/// <param name="Report"><c>null</c> when the file could not be read.</param>
/// <param name="Deleted">Whether the file is gone now. One that stays would be read again.</param>
public sealed record TakenCrashReport(CrashReport? Report, bool Deleted);

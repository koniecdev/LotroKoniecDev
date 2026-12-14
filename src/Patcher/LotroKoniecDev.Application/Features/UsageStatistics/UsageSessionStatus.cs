namespace LotroKoniecDev.Application.Features.UsageStatistics;

/// <summary>Sentry's session states that the app sends (spec 0021).</summary>
public enum UsageSessionStatus
{
    /// <summary>The session started and has not ended yet.</summary>
    Ok,

    /// <summary>The app ended normally.</summary>
    Exited,

    /// <summary>The app ended on an error that left a crash marker.</summary>
    Crashed,

    /// <summary>The app ended with no clean end and no marker: a power cut or a killed process.</summary>
    Abnormal
}

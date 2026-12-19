namespace LotroKoniecDev.Infrastructure.Windows.DatFile;

/// <summary>
/// A drive as the game search sees it. Readiness is asked only for a fixed drive, because asking a network
/// or CD drive can wait on it. The scan starts at <see cref="ScanRoot"/>, which a test points at a temporary folder.
/// </summary>
internal sealed record SearchDrive(string Name, DriveType Type, Func<bool> IsReady, string ScanRoot);

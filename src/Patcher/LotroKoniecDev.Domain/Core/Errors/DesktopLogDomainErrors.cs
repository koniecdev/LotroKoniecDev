using LotroKoniecDev.Domain.Core.BuildingBlocks;

namespace LotroKoniecDev.Domain.Core.Errors;

public static partial class DomainErrors
{
    /// <summary>The desktop app's own log file (#1716).</summary>
    public static class DesktopLog
    {
        public const string NotMovedCode = "DesktopLog.NotMoved";

        public static Error NotMoved(string path, string message) =>
            Error.IoError(NotMovedCode, $"The log '{path}' is full but was not moved aside, so it goes on in the same file: {message}");
    }
}

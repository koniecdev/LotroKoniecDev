using LotroKoniecDev.Domain.Core.BuildingBlocks;

namespace LotroKoniecDev.Domain.Core.Errors;

public static partial class DomainErrors
{
    /// <summary>The desktop app's clean start of the game's text file (spec 0022).</summary>
    public static class CleanStart
    {
        public const string AccessDeniedCode = "CleanStart.AccessDenied";

        public const string FileSystemErrorCode = "CleanStart.FileSystemError";

        /// <summary>Windows refuses the change, so the app lacks the rights to the game folder.</summary>
        public static Error AccessDenied(string path, string message) =>
            Error.IoError(AccessDeniedCode, $"Windows refuses a change of '{path}': {message}");

        public static Error FileSystemError(string path, string message) =>
            Error.IoError(FileSystemErrorCode, $"'{path}': {message}");
    }
}

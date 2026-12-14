using LotroKoniecDev.Domain.Core.BuildingBlocks;

namespace LotroKoniecDev.Domain.Core.Errors;

public static partial class DomainErrors
{
    /// <summary>The one-time write rights to a game folder that Windows protects (#1707).</summary>
    public static class GameFolderAccess
    {
        public const string PromptDeclinedCode = "GameFolderAccess.PromptDeclined";

        public const string GameFileUnreadableCode = "GameFolderAccess.GameFileUnreadable";

        public const string FolderChangedCode = "GameFolderAccess.FolderChanged";

        public const string FolderRefusedCode = "GameFolderAccess.FolderRefused";

        public const string ToolNotStartedCode = "GameFolderAccess.ToolNotStarted";

        public const string StillDeniedCode = "GameFolderAccess.StillDenied";

        public const string TreeUnreadableCode = "GameFolderAccess.TreeUnreadable";

        public static Error PromptDeclined =>
            Error.Failure(PromptDeclinedCode, "The Windows admin prompt was cancelled, so no rights changed.");

        public static Error GameFileUnreadable(string path, string message) =>
            Error.IoError(GameFileUnreadableCode, $"The game file '{path}' cannot be opened for reading: {message}");

        public static Error FolderChanged(string shownFolder, string folder) =>
            Error.Failure(FolderChangedCode,
                $"The player agreed to change the rights of '{shownFolder}', but the game file is now in '{folder}', so nothing changed.");

        public static Error FolderRefused(string folder, string reason) =>
            Error.Failure(FolderRefusedCode, $"The rights of '{folder}' were not changed: {reason}.");

        public static Error ToolNotStarted(string message) =>
            Error.Failure(ToolNotStartedCode, $"Windows' tool for rights could not be started: {message}");

        public static Error TreeUnreadable(string folder, string message) =>
            Error.IoError(TreeUnreadableCode, $"A folder inside '{folder}' cannot be read: {message}");

        public static Error StillDenied(string folder, int exitCode) =>
            Error.IoError(StillDeniedCode,
                $"Windows still refuses a write to the game file in '{folder}' after icacls ended with {exitCode}.");
    }
}

using LotroKoniecDev.Domain.Core.BuildingBlocks;

namespace LotroKoniecDev.Domain.Core.Errors;

public static partial class DomainErrors
{
    /// <summary>The desktop app's error reports (spec 0020).</summary>
    public static class ErrorReport
    {
        public const string CommentTooLongCode = "ErrorReport.CommentTooLong";

        public const string NetworkErrorCode = "ErrorReport.NetworkError";

        public const string LimitReachedCode = "ErrorReport.LimitReached";

        public const string RefusedCode = "ErrorReport.Refused";

        /// <summary>A 5xx answer: Sentry has trouble of its own, so the same data may go through later.</summary>
        public const string ServerErrorCode = "ErrorReport.ServerError";

        public const string FileSystemErrorCode = "ErrorReport.FileSystemError";

        /// <summary>The monthly limit of the plan, or too many reports in a short time.</summary>
        public static Error LimitReached =>
            Error.IoError(LimitReachedCode, "Sentry takes no more reports now (status 429).");

        public static Error CommentTooLong(int maxLength) =>
            Error.Validation(CommentTooLongCode, $"The comment may have at most {maxLength} characters.");

        public static Error NetworkError(string message) =>
            Error.IoError(NetworkErrorCode, $"Sentry could not be reached: {message}");

        public static Error Refused(int statusCode) =>
            Error.IoError(RefusedCode, $"Sentry answered with status {statusCode}.");

        public static Error ServerError(int statusCode) =>
            Error.IoError(ServerErrorCode, $"Sentry answered with status {statusCode}.");

        public static Error FileSystemError(string path, string message) =>
            Error.IoError(FileSystemErrorCode, $"'{path}': {message}");
    }
}

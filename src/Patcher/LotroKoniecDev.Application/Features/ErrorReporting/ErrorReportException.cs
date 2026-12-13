using System.Diagnostics;
using System.Reflection;
using System.Text.RegularExpressions;

namespace LotroKoniecDev.Application.Features.ErrorReporting;

/// <summary>An exception as plain data, so a crash survives the process it ended.</summary>
/// <param name="Frames">The call stack, the newest call first, as .NET gives it.</param>
public sealed partial record ErrorReportException(
    string Type,
    string Message,
    IReadOnlyList<ErrorReportFrame> Frames,
    IReadOnlyList<ErrorReportException> InnerExceptions)
{
    public static ErrorReportException From(Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        IEnumerable<Exception> inners = exception switch
        {
            AggregateException aggregate => aggregate.InnerExceptions,
            { InnerException: { } inner } => [inner],
            _ => []
        };

        return new ErrorReportException(
            exception.GetType().FullName ?? exception.GetType().Name,
            exception.Message,
            new StackTrace(exception, fNeedFileInfo: true).GetFrames()
                .Select(ToFrame)
                .OfType<ErrorReportFrame>()
                .ToList(),
            inners.Select(From).ToList());
    }

    private static ErrorReportFrame? ToFrame(StackFrame frame)
    {
        if (frame.GetMethod() is not { } method)
        {
            return null;
        }

        (string module, string function) = NameOf(method);
        int line = frame.GetFileLineNumber();
        return new ErrorReportFrame(module, function, FileNameOf(frame.GetFileName()), line > 0 ? line : null);
    }

    /// <summary>
    /// The compiler moves an async method into a class of its own, such as <c>&lt;PlayAsync&gt;d__18</c>. The
    /// number changes when a method is added above it, and Sentry would then open a new issue for the same error.
    /// </summary>
    private static (string Module, string Function) NameOf(MethodBase method)
    {
        Type? type = method.DeclaringType;
        return type is { DeclaringType: { } outer } && StateMachineName().Match(type.Name) is { Success: true } match
            ? (outer.FullName ?? outer.Name, match.Groups["method"].Value)
            : (type?.FullName ?? string.Empty, method.Name);
    }

    /// <summary>The path is the build machine's, so only the name says something.</summary>
    private static string? FileNameOf(string? path) => path?[(path.LastIndexOfAny(['\\', '/']) + 1)..];

    [GeneratedRegex(@"\A<(?<method>\w+)>d__\d+(?:`\d+)?\z", RegexOptions.CultureInvariant)]
    private static partial Regex StateMachineName();
}

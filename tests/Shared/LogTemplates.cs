using System.Reflection;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.Tests.Shared;

/// <summary>
/// Every <c>[LoggerMessage]</c> template of an assembly, so a test can check which log lines an alert rule
/// matches, a line added later included.
/// </summary>
internal static class LogTemplates
{
    public static IReadOnlyList<LogTemplate> In(Assembly assembly) =>
    [
        .. assembly.GetTypes()
            .SelectMany(type => type.GetMethods(
                BindingFlags.Static | BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
            .Select(method => method.GetCustomAttribute<LoggerMessageAttribute>())
            .OfType<LoggerMessageAttribute>()
            .Select(attribute => new LogTemplate(attribute.EventId, attribute.Level, attribute.Message))
    ];
}

/// <param name="Level"><see cref="LogLevel.None"/> when the caller picks the level for each line.</param>
internal sealed record LogTemplate(int EventId, LogLevel Level, string Message)
{
    /// <summary>
    /// The part of the JSON log line that holds the template.
    /// </summary>
    public string JsonProperty => $"\"@mt\":\"{Message}\"";
}

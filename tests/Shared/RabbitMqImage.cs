using System.Text.RegularExpressions;

namespace LotroKoniecDev.Tests.Shared;

/// <summary>
/// The broker image the servers run, read from the one RabbitMQ pin in <c>compose.hetzner.yaml</c>.
/// Dependabot moves that pin, so its pull request runs every test broker on the new image (#1739,
/// ADR-0015 §4).
/// </summary>
/// <remarks>
/// Linked into each suite that starts a real broker. The pin carries the management UI the tests do not
/// need: the same bytes as the servers matter more than a smaller image.
/// </remarks>
internal static partial class RabbitMqImage
{
    private const string ComposeFileName = "compose.hetzner.yaml";
    private const string SolutionFileName = "LotroKoniecDev.slnx";

    private static readonly Lazy<string> ServerImage = new(ReadServerImage);

    public static string Name => ServerImage.Value;

    /// <summary>
    /// Finds the reference on the one line whose first text is <c>image: rabbitmq:</c>, by the rule the
    /// daily image scan reads the file with (<c>scripts/ci/list-third-party-images.sh</c>).
    /// </summary>
    public static string Parse(string composeText)
    {
        ArgumentNullException.ThrowIfNull(composeText);

        MatchCollection matches = ImageLine().Matches(composeText);

        if (matches.Count != 1)
        {
            throw new InvalidOperationException(
                $"{ComposeFileName} must have exactly one 'image: rabbitmq:…' line, but it has {matches.Count}.");
        }

        string reference = matches[0].Groups["reference"].Value;

        return PlainReference().IsMatch(reference)
            ? reference
            : throw new InvalidOperationException(
                $"{ComposeFileName} pins '{reference}', which is not rabbitmq:<tag> or rabbitmq:<tag>@sha256:<digest>.");
    }

    private static string ReadServerImage()
    {
        return Parse(File.ReadAllText(Path.Combine(FindSolutionDirectory(), ComposeFileName)));
    }

    private static string FindSolutionDirectory()
    {
        DirectoryInfo? directory = new(AppContext.BaseDirectory);

        while (directory is not null)
        {
            if (File.Exists(Path.Combine(directory.FullName, SolutionFileName)))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        throw new InvalidOperationException(
            $"Could not find the solution directory ({SolutionFileName}) above {AppContext.BaseDirectory}.");
    }

    [GeneratedRegex(@"^[ \t]*image:[ \t]*(?<reference>rabbitmq:[^\r\n]*?)[ \t]*\r?$", RegexOptions.Multiline)]
    private static partial Regex ImageLine();

    [GeneratedRegex(@"^rabbitmq:[A-Za-z0-9._-]+(@sha256:[0-9a-f]{64})?$")]
    private static partial Regex PlainReference();
}

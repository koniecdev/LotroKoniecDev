using System.Text;

namespace LotroKoniecDev.Infrastructure.GameSearch;

/// <summary>
/// Reads where Steam keeps the game: the library list in a Steam folder and the game's app manifest in a
/// library (#1682). Every account on the PC may write the Steam folder (ADR-0069), so each file has a size
/// cap and a folder name from a manifest must be one plain folder name. It logs nothing: the locator does.
/// </summary>
public sealed class SteamLibraryReader
{
    public const int MaxFileBytes = 1024 * 1024;

    public const int MaxDepth = SteamKeyValuesParser.MaxDepth;

    private const string LotroAppId = "212500";

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);

    public SteamLibraryList ReadLibraries(string steamFolder)
    {
        string file = Path.Join(steamFolder, "steamapps", "libraryfolders.vdf");
        (SteamFileStatus status, IReadOnlyList<SteamKeyValue> pairs, FileSystemProblem? problem) = ReadKeyValues(file);
        IReadOnlyList<string> libraries = pairs
            .Where(IsLibraryPath)
            .Select(pair => pair.Value)
            .ToList();

        return new SteamLibraryList(file, status, libraries, problem);
    }

    public SteamInstallFolder ReadInstallFolder(string library)
    {
        string file = Path.Join(library, "steamapps", $"appmanifest_{LotroAppId}.acf");
        (SteamFileStatus status, IReadOnlyList<SteamKeyValue> pairs, FileSystemProblem? problem) = ReadKeyValues(file);
        if (status is not SteamFileStatus.Read)
        {
            return new SteamInstallFolder(file, status, null, problem);
        }

        string? name = pairs.FirstOrDefault(IsInstallFolder)?.Value;
        return name switch
        {
            null => new SteamInstallFolder(file, SteamFileStatus.Broken, null, null),
            _ when IsSingleFolderName(name) => new SteamInstallFolder(file, SteamFileStatus.Read, name, null),
            _ => new SteamInstallFolder(file, SteamFileStatus.NotAFolderName, null, null)
        };
    }

    /// <summary>
    /// A name that cannot leave the library when it is joined to it: no separator, no drive, no <c>..</c>,
    /// and no trailing dot or space, which Windows drops from a path. A name that could break a log line
    /// (<see cref="LogSafeText.CanBreakALine"/>) is refused too.
    /// </summary>
    internal static bool IsSingleFolderName(string name) =>
        !string.IsNullOrWhiteSpace(name)
        && !name.EndsWith('.')
        && !name.EndsWith(' ')
        && !name.Any(character => character is '\\' or '/' or ':' || LogSafeText.CanBreakALine(character));

    private static (SteamFileStatus Status, IReadOnlyList<SteamKeyValue> Pairs, FileSystemProblem? Problem) ReadKeyValues(string file)
    {
        try
        {
            using FileStream stream = new(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
            using MemoryStream content = new();
            byte[] chunk = new byte[16 * 1024];
            int read;
            while ((read = stream.Read(chunk)) > 0)
            {
                if (content.Length + read > MaxFileBytes)
                {
                    return (SteamFileStatus.TooLarge, [], null);
                }

                content.Write(chunk, 0, read);
            }

            SteamKeyValues parsed = SteamKeyValuesParser.Parse(Utf8.GetString(content.GetBuffer(), 0, (int)content.Length));
            return (parsed.Status, parsed.Pairs, null);
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return (SteamFileStatus.Missing, [], null);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return (SteamFileStatus.Unreadable, [], FileSystemProblem.From(ex));
        }
    }

    /// <summary>
    /// Steam writes <c>"1" { "path" "…" }</c> today and wrote <c>"1" "…"</c> before, with other keys next to
    /// the numbered ones in the old format. The root key's case differs between the two.
    /// </summary>
    private static bool IsLibraryPath(SteamKeyValue pair) =>
        !string.IsNullOrWhiteSpace(pair.Value)
        && pair.Keys switch
        {
            [string root, string number] => IsLibraryRoot(root) && IsNumber(number),
            [string root, string number, string name] =>
                IsLibraryRoot(root) && IsNumber(number) && name.Equals("path", StringComparison.OrdinalIgnoreCase),
            _ => false
        };

    private static bool IsInstallFolder(SteamKeyValue pair) =>
        pair.Keys is [string root, string key]
        && root.Equals("AppState", StringComparison.OrdinalIgnoreCase)
        && key.Equals("installdir", StringComparison.OrdinalIgnoreCase);

    private static bool IsLibraryRoot(string key) => key.Equals("libraryfolders", StringComparison.OrdinalIgnoreCase);

    private static bool IsNumber(string key) => key.Length > 0 && key.All(char.IsAsciiDigit);
}

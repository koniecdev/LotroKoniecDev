using System.IO.Enumeration;

namespace LotroKoniecDev.Infrastructure.GameSearch;

/// <summary>
/// Looks for a file under one folder, one folder at a time, so an error in one folder skips only that folder
/// (#1682). It never enters a folder link: a link may point back up, and Windows may refuse to follow one in
/// the first session after an install (#1719). That also leaves out a volume mounted in a folder.
/// </summary>
public sealed class GameFileWalk
{
    private static readonly EnumerationOptions ListingOptions = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = false,
        AttributesToSkip = 0
    };

    private readonly Func<string, string, IEnumerable<FolderEntry>> _listFolder;

    /// <summary>
    /// The link and System filters apply to the entries a listing returns, never to the root: a drive's root
    /// is marked Hidden and System. A listing that fails part way keeps the subfolders it already returned.
    /// </summary>
    public GameFileWalkResult Walk(string root, string fileName)
    {
        List<string> hits = [];
        List<GivenUpFolder> givenUp = [];
        int foldersRead = 0;
        int foldersRefused = 0;
        int linksSkipped = 0;
        int systemFoldersSkipped = 0;
        Queue<string> toList = new([root]);

        while (toList.TryDequeue(out string? folder))
        {
            try
            {
                foreach (FolderEntry entry in _listFolder(folder, fileName))
                {
                    if (!entry.IsFolder)
                    {
                        hits.Add(entry.Path);
                    }
                    else if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint))
                    {
                        linksSkipped++;
                    }
                    else if (entry.Attributes.HasFlag(FileAttributes.System))
                    {
                        systemFoldersSkipped++;
                    }
                    else
                    {
                        toList.Enqueue(entry.Path);
                    }
                }

                foldersRead++;
            }
            catch (UnauthorizedAccessException)
            {
                foldersRefused++;
            }
            catch (Exception ex) when (ex is IOException or OperationCanceledException)
            {
                // Windows error 995 reaches .NET as OperationCanceledException; this walk has no token of its own.
                givenUp.Add(new GivenUpFolder(folder, FileSystemProblem.From(ex)));
            }
        }

        return new GameFileWalkResult(hits, foldersRead, foldersRefused, linksSkipped, systemFoldersSkipped, givenUp);
    }

    public GameFileWalk()
        : this(ListFolder)
    {
    }

    /// <summary>Tests list folders that throw, because no real folder can be made to fail with any Windows error.</summary>
    internal GameFileWalk(Func<string, string, IEnumerable<FolderEntry>> listFolder)
    {
        _listFolder = listFolder;
    }

    /// <summary>Only folders and the wanted file become entries, so a drive full of files costs no objects.</summary>
    private static IEnumerable<FolderEntry> ListFolder(string folder, string fileName) =>
        new FileSystemEnumerable<FolderEntry>(
            folder,
            (ref FileSystemEntry entry) => new FolderEntry(entry.ToFullPath(), entry.IsDirectory, entry.Attributes),
            ListingOptions)
        {
            ShouldIncludePredicate = (ref FileSystemEntry entry) =>
                entry.IsDirectory || entry.FileName.Equals(fileName, StringComparison.OrdinalIgnoreCase)
        };
}

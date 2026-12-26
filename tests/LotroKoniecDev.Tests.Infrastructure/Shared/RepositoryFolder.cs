namespace LotroKoniecDev.Tests.Infrastructure.Shared;

/// <summary>The checkout the tests were built in, for a test that reads a file which no project copies.</summary>
internal static class RepositoryFolder
{
    public static string Find()
    {
        DirectoryInfo? folder = new(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "LotroKoniecDev.slnx")))
        {
            folder = folder.Parent;
        }

        return folder?.FullName ?? throw new DirectoryNotFoundException("No folder above the tests holds LotroKoniecDev.slnx.");
    }
}

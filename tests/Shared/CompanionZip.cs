using System.IO.Compression;
using System.Text;

namespace LotroKoniecDev.Tests.Shared;

/// <summary>
/// Builds the zip an admin uploads. The fixture files are cut from the real LOTRO Companion data and stand here
/// under their real names.
/// </summary>
internal static class CompanionZip
{
    public const string Quests = "lore/quests.xml";
    public const string Deeds = "lore/deeds.xml";
    public const string QuestCategories = "lore/enums/QuestCategory.xml";
    public const string QuestCategoryLabels = "lore/labels/en/enum-QuestCategory.xml";
    public const string DeedCategories = "lore/enums/DeedCategory.xml";
    public const string DeedCategoryLabels = "lore/labels/en/enum-DeedCategory.xml";

    public static byte[] Of(params (string Path, string Content)[] files)
    {
        using MemoryStream zip = new();
        using (ZipArchive archive = new(zip, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach ((string path, string content) in files)
            {
                using Stream entry = archive.CreateEntry(path).Open();
                entry.Write(Encoding.UTF8.GetBytes(content));
            }
        }

        return zip.ToArray();
    }

    public static byte[] OfFixtures(params string[] paths) =>
        Of([.. paths.Select(path => (path, FixtureOf(path)))]);

    /// <summary>All six files: 8 quests with 71 texts and 4 deeds with 33 texts.</summary>
    public static byte[] OfEveryFixture() =>
        OfFixtures(Quests, Deeds, QuestCategories, QuestCategoryLabels, DeedCategories, DeedCategoryLabels);

    public static string FixtureOf(string path)
    {
        string file = path switch
        {
            Quests => "quests-sample.xml",
            Deeds => "deeds-sample.xml",
            _ => path["lore/".Length..]
        };

        return File.ReadAllText(Path.Combine([AppContext.BaseDirectory, "TestData", "companion", .. file.Split('/')]));
    }
}

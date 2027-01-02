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

    /// <summary>In LOTRO Companion it stands at the root of a repository of its own.</summary>
    public const string Items = "items.xml";

    public const string ItemClasses = "lore/enums/ItemClass.xml";
    public const string ItemClassLabels = "lore/labels/en/enum-ItemClass.xml";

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

    /// <summary>
    /// These files, and an empty category list for every kind in them that has none, because the import refuses a zip
    /// without one (#1974).
    /// </summary>
    public static byte[] OfWithLists(params (string Path, string Content)[] files) => Of([.. files, .. MissingListsOf(files)]);

    public static byte[] OfFixtures(params string[] paths) =>
        Of([.. paths.Select(path => (path, FixtureOf(path)))]);

    /// <summary>The six files of quests and deeds: 8 quests with 71 texts and 4 deeds with 33 texts.</summary>
    public static byte[] OfEveryFixture() =>
        OfFixtures(Quests, Deeds, QuestCategories, QuestCategoryLabels, DeedCategories, DeedCategoryLabels);

    /// <summary>10 items with 23 texts, 8 of them names that the import finds. Three more items are left out.</summary>
    public static byte[] OfItemFixtures() => OfFixtures(Items, ItemClasses, ItemClassLabels);

    /// <summary>The empty files that <see cref="OfWithLists"/> adds.</summary>
    public static IEnumerable<(string Path, string Content)> MissingListsOf(params (string Path, string Content)[] files)
    {
        (string Data, string List, string Labels)[] kinds =
        [
            ("quests.xml", QuestCategories, QuestCategoryLabels),
            ("deeds.xml", DeedCategories, DeedCategoryLabels),
            (Items, ItemClasses, ItemClassLabels)
        ];

        return kinds
            .Where(kind => files.Any(file => file.Path.EndsWith(kind.Data, StringComparison.OrdinalIgnoreCase)))
            .SelectMany(kind => new[] { (Path: kind.List, Content: "<enum/>"), (Path: kind.Labels, Content: "<labels/>") })
            .Where(list => files.All(file => file.Path != list.Path));
    }

    public static string FixtureOf(string path)
    {
        string file = path switch
        {
            Quests => "quests-sample.xml",
            Deeds => "deeds-sample.xml",
            Items => "items-sample.xml",
            _ => path["lore/".Length..]
        };

        return File.ReadAllText(Path.Combine([AppContext.BaseDirectory, "TestData", "companion", .. file.Split('/')]));
    }
}

using System.Globalization;
using System.Text;
using System.Xml.Linq;
using LotroKoniecDev.Tests.Shared;
using Microsoft.Playwright;

namespace LotroKoniecDev.Frontend.E2E.Tests.Infrastructure;

/// <summary>
/// The quests and the deeds of the catalog flows, uploaded once per stack through the site as the admin (#1952). An
/// import replaces every quest and deed, so a flow that imports another zip must carry these too. The zip with
/// the golden quest (#373) does, and only the flow of that quest uploads it.
/// </summary>
internal sealed class CatalogSeed
{
    internal const string DatasetLabel = "Browser tests";

    /// <summary>Two pages of 25.</summary>
    internal const int Quests = 26;

    /// <summary>The one quest that also names a text we have no row for.</summary>
    internal const int QuestWithAMissingText = 1;

    /// <summary>Each quest has a text file of its own, from this number up.</summary>
    internal const int FirstFileId = 620_757_100;

    /// <summary>The GossipId of a quest's name in the real files.</summary>
    internal const int NameGossipId = 228_870_261;

    /// <summary>The quest with a text of every sort its page shows (#370). It has a text file of its own too.</summary>
    internal const int FullQuestDid = 1_879_900_900;

    internal const int FullQuestFileId = 620_757_900;

    /// <summary>The quest a translator walks through in the editor (#371), with a name too long for one line of a phone.</summary>
    internal const int WalkQuestDid = 1_879_900_901;

    internal const int WalkQuestFileId = 620_757_901;

    /// <summary>A real quest of the LOTRO Companion sample, in the Shire (#373).</summary>
    internal const int GoldenQuestDid = 1_879_048_195;

    internal const int GoldenQuestFileId = 620_767_095;

    internal const string GoldenQuestName = "The Bird and Baby";

    /// <summary>The quests of the zone with parts (#1974), and the one of them that the flow opens.</summary>
    internal const int MoriaQuests = 5;

    internal const int MoriaDeeds = 2;

    private const int FirstStartPageDid = 1_879_900_800;
    private const int FirstStartPageFileId = 620_757_800;
    private const string QuestKind = "quest";
    private const string DeedKind = "deed";

    private const int DescriptionGossipId = 54_354_734;
    private const int FirstDid = 1_879_900_000;
    private const int FirstCategoryCode = 22;
    private const string PlainCategory = "Shire";
    private const int FirstGoalGossipId = 11;
    private const int FirstDialogGossipId = 12;
    private const int SecondGoalGossipId = 21;
    private const int EndDialogGossipId = 31;
    private const int UnnamedGossipId = 41;
    private const int UntranslatableGossipId = 42;

    private bool _seeded;

    /// <summary>In every quest's name, so the flow finds its own quests.</summary>
    public string Token { get; } = $"catlg{Guid.NewGuid():N}"[..13];

    /// <summary>
    /// In every English text of the full quest. Not <see cref="Token"/>, so the list flow still finds only its own.
    /// </summary>
    public string FullQuestToken { get; } = $"fllqs{Guid.NewGuid():N}"[..13];

    /// <summary>
    /// The rows of the full quest's file. The quest also names a description we have no row for, and does not name
    /// the last two rows.
    /// </summary>
    public IReadOnlyList<(int GossipId, string English)> FullQuestTexts =>
    [
        (NameGossipId, $"Quest of {FullQuestToken}"),
        (FirstGoalGossipId, $"First goal of {FullQuestToken}"),
        (FirstDialogGossipId, $"First dialog of {FullQuestToken}"),
        (SecondGoalGossipId, $"Second goal of {FullQuestToken}"),
        (EndDialogGossipId, $"Last words of {FullQuestToken}"),
        (UnnamedGossipId, $"Unnamed text of {FullQuestToken}"),
        (UntranslatableGossipId, "...")
    ];

    /// <summary>In every English text of the walked quest.</summary>
    public string WalkQuestToken { get; } = $"wlkqs{Guid.NewGuid():N}"[..13];

    public string WalkQuestName => $"A quest of {WalkQuestToken} with a name that is far too long for one line on the screen of a phone";

    /// <summary>In the order of the quest. No English ends with a full stop, so the typed Polish has none.</summary>
    public IReadOnlyList<(int GossipId, string English)> WalkQuestTexts =>
    [
        (NameGossipId, WalkQuestName),
        (FirstGoalGossipId, $"First goal of {WalkQuestToken}"),
        (FirstDialogGossipId, $"First dialog of {WalkQuestToken}"),
        (SecondGoalGossipId, $"Second goal of {WalkQuestToken}")
    ];

    /// <summary>In every English text of the golden quest. Its name in the catalog stays the real one.</summary>
    public string GoldenQuestToken { get; } = $"gldqs{Guid.NewGuid():N}"[..13];

    /// <summary>The GossipIds of the sample, in the order of the quest. No English ends with a full stop here either.</summary>
    public IReadOnlyList<(int GossipId, string English)> GoldenQuestTexts =>
    [
        (NameGossipId, $"Name of {GoldenQuestToken}"),
        (DescriptionGossipId, $"Description of {GoldenQuestToken}"),
        (218_649_169, $"First words of {GoldenQuestToken}"),
        (94_621_393, $"Goal of {GoldenQuestToken}"),
        (218_649_170, $"Dialog of {GoldenQuestToken}"),
        (22_075_073, $"First progress of {GoldenQuestToken}"),
        (22_075_074, $"Second progress of {GoldenQuestToken}")
    ];

    /// <summary>In the name of every quest and deed of the start page's flows, and in no other one.</summary>
    public string StartPageToken { get; } = $"strtp{Guid.NewGuid():N}"[..13];

    /// <summary>
    /// The entries behind the start page (#1974): a zone with parts, one with an accent, two books of the story,
    /// deeds, and a zone whose parts all have other names. The upload gives no notice.
    /// </summary>
    public IReadOnlyList<StartPageEntry> StartPageEntries =>
    [
        .. new (string Kind, string Category, int Level)[]
            {
                (QuestKind, "Moria: The Great Delving", 50),
                (QuestKind, "Moria: The Great Delving", 51),
                (QuestKind, "Moria: Silvertine Lodes", 53),
                (QuestKind, "Moria", 55),
                (QuestKind, "Lothlórien", 60),
                (QuestKind, "Epic - Vol. I, Book 9: The Shores of Evendim", -1),
                (QuestKind, "Epic - Vol. I, Book 10: The City of the Kings", -1),
                (DeedKind, "Moria", 60),
                (DeedKind, "Moria", 60),
                (DeedKind, "Reputation", 1),
                (QuestKind, "Dunland: Bonevales", 70),
                (QuestKind, "Dunland: Gravenwood", 72),
                (QuestKind, "Moria: Durin's Way", 54)
            }
            .Select((entry, index) => new StartPageEntry(
                entry.Kind,
                FirstStartPageDid + index,
                FirstStartPageFileId + index,
                string.Create(CultureInfo.InvariantCulture, $"Entry {index + 1:00} of {StartPageToken}"),
                entry.Category,
                entry.Level))
    ];

    public static int DidOf(int quest) => FirstDid + quest;

    public string NameOf(int quest) => string.Create(CultureInfo.InvariantCulture, $"Quest {quest:00} of {Token}");

    /// <summary>
    /// The rows of the quests' names must be in the database first (<see cref="TranslationRowsSeed"/>), and the page
    /// must already be signed in as the admin.
    /// </summary>
    public async Task EnsureSeededAsync(IPage page, string frontendBaseUrl)
    {
        if (_seeded)
        {
            return;
        }

        await UploadAsync(page, frontendBaseUrl, withGoldenQuest: false);
        _seeded = true;
    }

    /// <summary>The page must already be signed in as the admin.</summary>
    public async Task UploadAsync(IPage page, string frontendBaseUrl, bool withGoldenQuest)
    {
        await page.GotoAsync($"{frontendBaseUrl}/import-export");
        await ChooseZipAsync(page, withGoldenQuest);
        await page.GetByRole(AriaRole.Button, new() { Name = "Wgraj katalog", Exact = true }).ClickAsync();
        await page.GetByText($"Zapisano katalog „{DatasetLabel}”.", new() { Exact = true }).WaitForAsync(new() { Timeout = 30_000 });
    }

    /// <summary>Fills in the upload form of <c>/import-export</c> and does not send it.</summary>
    public async Task ChooseZipAsync(IPage page, bool withGoldenQuest = false)
    {
        await page.GetByLabel("Etykieta danych", new() { Exact = true }).FillAsync(DatasetLabel);
        await page.GetByLabel("Plik zip", new() { Exact = true }).SetInputFilesAsync(new FilePayload
        {
            Name = "companion.zip",
            MimeType = "application/zip",
            Buffer = CompanionZip.Of(
                (CompanionZip.Quests, QuestsXml(withGoldenQuest)),
                (CompanionZip.QuestCategories, CategoryList("QuestCategory", CategoriesOf(QuestKind))),
                (CompanionZip.QuestCategoryLabels, CategoryLabels(CategoriesOf(QuestKind))),
                (CompanionZip.Deeds, $"<deeds>{StartPageXml(DeedKind)}</deeds>"),
                (CompanionZip.DeedCategories, CategoryList("DeedCategory", CategoriesOf(DeedKind))),
                (CompanionZip.DeedCategoryLabels, CategoryLabels(CategoriesOf(DeedKind))))
        });
    }

    private static string CategoryList(string name, IReadOnlyList<string> categories) =>
        $"""<enum name="{name}">{string.Concat(categories.Select((_, index) => $"""<entry code="{FirstCategoryCode + index}" name="key:620757000:{index}"/>"""))}</enum>""";

    private static string CategoryLabels(IReadOnlyList<string> categories) =>
        $"""<labels locale="en">{string.Concat(categories.Select((category, index) => $"""<label key="key:620757000:{index}" value="{category}"/>"""))}</labels>""";

    private static string GoldenQuestXml() =>
        XDocument.Parse(CompanionZip.FixtureOf(CompanionZip.Quests))
            .Descendants(QuestKind)
            .Single(quest => (int?)quest.Attribute("id") == GoldenQuestDid)
            .ToString();

    /// <summary>The place of a category here gives its number in the files. The Shire is the one of the plain quests.</summary>
    private string[] CategoriesOf(string kind) =>
        [.. StartPageEntries.Where(entry => entry.Kind == kind).Select(entry => entry.Category).Prepend(PlainCategory).Distinct()];

    private string StartPageXml(string kind)
    {
        string[] categories = CategoriesOf(kind);

        return string.Concat(StartPageEntries.Where(entry => entry.Kind == kind).Select(entry =>
            $"""<{kind} id="{entry.Did}" name="{entry.Name}" rawName="key:{entry.FileId}:{NameGossipId}" category="{FirstCategoryCode + categories.IndexOf(entry.Category)}" level="{entry.Level}"/>"""));
    }

    private string QuestsXml(bool withGoldenQuest)
    {
        StringBuilder xml = new("<quests>");
        for (int quest = 1; quest <= Quests; quest++)
        {
            int fileId = FirstFileId + quest;
            string description = quest == QuestWithAMissingText ? $"description=\"key:{fileId}:{DescriptionGossipId}\"" : string.Empty;
            xml.AppendLine(
                CultureInfo.InvariantCulture,
                $"""<quest id="{DidOf(quest)}" name="{NameOf(quest)}" rawName="key:{fileId}:{NameGossipId}" category="22" level="{quest}" {description}/>""");
        }

        xml.AppendLine(
            CultureInfo.InvariantCulture,
            $"""
             <quest id="{FullQuestDid}" name="Quest of {FullQuestToken}" rawName="key:{FullQuestFileId}:{NameGossipId}" category="22" level="30" description="key:{FullQuestFileId}:{DescriptionGossipId}">
               <objectives>
                 <objective index="1" text="key:{FullQuestFileId}:{FirstGoalGossipId}"><dialog text="key:{FullQuestFileId}:{FirstDialogGossipId}"/></objective>
                 <objective index="2" text="key:{FullQuestFileId}:{SecondGoalGossipId}"/>
               </objectives>
               <endDialog text="key:{FullQuestFileId}:{EndDialogGossipId}"/>
             </quest>
             """);
        xml.AppendLine(
            CultureInfo.InvariantCulture,
            $"""
             <quest id="{WalkQuestDid}" name="{WalkQuestName}" rawName="key:{WalkQuestFileId}:{NameGossipId}" category="22" level="31">
               <objectives>
                 <objective index="1" text="key:{WalkQuestFileId}:{FirstGoalGossipId}"><dialog text="key:{WalkQuestFileId}:{FirstDialogGossipId}"/></objective>
                 <objective index="2" text="key:{WalkQuestFileId}:{SecondGoalGossipId}"/>
               </objectives>
             </quest>
             """);

        if (withGoldenQuest)
        {
            xml.AppendLine(GoldenQuestXml());
        }

        return xml.Append(StartPageXml(QuestKind)).Append("</quests>").ToString();
    }

    /// <param name="Kind">The name of its element in the file.</param>
    internal sealed record StartPageEntry(string Kind, int Did, int FileId, string Name, string Category, int Level);
}

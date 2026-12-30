using System.Globalization;
using System.Text;
using LotroKoniecDev.Tests.Shared;
using Microsoft.Playwright;

namespace LotroKoniecDev.Frontend.E2E.Tests.Infrastructure;

/// <summary>
/// The quests of the catalog flows, uploaded once per stack through the site as the admin (#1952). An import
/// replaces every quest, so a flow that imports another zip must carry these quests too.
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

    private const int DescriptionGossipId = 54_354_734;
    private const int FirstDid = 1_879_900_000;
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

        await page.GotoAsync($"{frontendBaseUrl}/import-export");
        await ChooseZipAsync(page);
        await page.GetByRole(AriaRole.Button, new() { Name = "Wgraj katalog", Exact = true }).ClickAsync();
        await page.GetByText($"Zapisano katalog „{DatasetLabel}”.", new() { Exact = true }).WaitForAsync(new() { Timeout = 30_000 });
        _seeded = true;
    }

    /// <summary>Fills in the upload form of <c>/import-export</c> and does not send it.</summary>
    public async Task ChooseZipAsync(IPage page)
    {
        await page.GetByLabel("Etykieta danych", new() { Exact = true }).FillAsync(DatasetLabel);
        await page.GetByLabel("Plik zip", new() { Exact = true }).SetInputFilesAsync(new FilePayload
        {
            Name = "companion.zip",
            MimeType = "application/zip",
            Buffer = CompanionZip.Of(
                (CompanionZip.Quests, QuestsXml()),
                (CompanionZip.QuestCategories, """<enum name="QuestCategory"><entry code="22" name="key:620757000:257582277"/></enum>"""),
                (CompanionZip.QuestCategoryLabels, """<labels locale="en"><label key="key:620757000:257582277" value="Shire"/></labels>"""))
        });
    }

    private string QuestsXml()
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

        return xml.Append("</quests>").ToString();
    }
}

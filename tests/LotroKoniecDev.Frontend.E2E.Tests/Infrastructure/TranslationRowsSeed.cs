using System.Globalization;
using System.Text;
using Microsoft.Playwright;

namespace LotroKoniecDev.Frontend.E2E.Tests.Infrastructure;

/// <summary>
/// The translation rows of every flow that needs them, seeded once per stack through the site as the admin
/// (ADR-0009 §5 amendment). An import removes every row it does not carry, so the flows share one import,
/// and each list flow searches for its own token. The flows of one collection run one at a time, so the seed
/// needs no lock.
/// </summary>
internal sealed class TranslationRowsSeed
{
    internal const int WayBackFileId = 620_756_992;
    internal const int InlineSaveFileId = 620_756_993;
    internal const int SaveAndNextFileId = 620_756_994;
    internal const int FillLayoutFileId = 620_756_995;
    internal const int FillFlowFileId = 620_756_996;
    internal const int ApproveLayoutFileId = 620_756_997;
    internal const int AuthorColumnFileId = 620_756_998;
    internal const int GlossaryFileId = 620_756_999;
    internal const int CopyTextFileId = 620_757_000;
    internal const int HistoryFileId = 620_757_001;
    internal const int StaleSaveFileId = 620_757_002;
    internal const int ManyRowsFileId = 620_757_003;

    /// <summary>One row the long-named author saves, and one that ends with a change waiting (#1544).</summary>
    internal const int AuthorColumnRows = 2;

    /// <summary>One row per flow of the stale save (#1589).</summary>
    internal const int StaleSaveRows = 2;

    /// <summary>
    /// Each fill group's rows share one English, so a row of the group offers to fill the other ones (#1587).
    /// The layout flow never fills its group, so the flows do not depend on each other's order.
    /// </summary>
    internal const int FillGroupRows = 4;

    /// <summary>The editor shows 50 other rows with the same English, and links to the whole list when there are more (#1935).</summary>
    internal const int ManyRows = 52;

    /// <summary>
    /// Two pages of 25 per flow, and the second page still has rows after a save moves one row out of a
    /// status filter.
    /// </summary>
    internal const int RowsPerFlow = 30;

    /// <summary>The one inline-save row whose English has a placeholder, so a Polish text without it is refused.</summary>
    internal const int InlineSavePlaceholderGossipId = 22;

    /// <summary>
    /// The one copy row whose English is hard to copy exactly (<see cref="CopyTextEnglish"/>). Not the first
    /// row, so a flow can also use a first row of one short line.
    /// </summary>
    internal const int CopyTextGossipId = 2;

    private const string GameVersion = "48";

    private static readonly LocatorWaitForOptions LongWait = new() { Timeout = 30_000 };

    private readonly CatalogSeed _catalog;

    private bool _versionRegistered;
    private bool _seeded;

    public string WayBackToken { get; } = NewToken("waybk");

    public string InlineSaveToken { get; } = NewToken("inlsv");

    public string SaveAndNextToken { get; } = NewToken("svnxt");

    public string FillLayoutToken { get; } = NewToken("fllay");

    public string FillFlowToken { get; } = NewToken("flflw");

    public string ApproveLayoutToken { get; } = NewToken("aplay");

    public string AuthorColumnToken { get; } = NewToken("autcl");

    /// <summary>Also the glossary term that flow adds, so no other flow's English holds it (spec 0024).</summary>
    public string GlossaryToken { get; } = NewToken("glsry");

    public string CopyTextToken { get; } = NewToken("cptxt");

    /// <summary>
    /// Spaces at the start, doubled and at the end, HTML characters, a placeholder, the two typed characters of
    /// \n and \q, and an end mark.
    /// </summary>
    public string CopyTextEnglish =>
        $"""  'You keep  <--DO_NOT_TOUCH!--> & <b>{CopyTextToken}</b>.\n\n\qRest now.\q'[ps] """;

    public string HistoryToken { get; } = NewToken("histr");

    public string StaleSaveToken { get; } = NewToken("stlsv");

    /// <summary>In the one English that all rows of its group share.</summary>
    public string ManyRowsToken { get; } = NewToken("manyr");

    /// <summary>The page must already be signed in as the admin.</summary>
    public async Task EnsureSeededAsync(IPage page, string frontendBaseUrl)
    {
        if (_seeded)
        {
            return;
        }

        // The version stays registered when the import fails, and a second registration would never succeed.
        if (!_versionRegistered)
        {
            await RegisterGameVersionAsync(page, frontendBaseUrl);
            _versionRegistered = true;
        }

        await ImportRowsAsync(page, frontendBaseUrl);
        _seeded = true;
    }

    public TranslationRowsSeed(CatalogSeed catalog)
    {
        _catalog = catalog;
    }

    private static string NewToken(string prefix) => $"{prefix}{Guid.NewGuid():N}"[..13];

    private static async Task RegisterGameVersionAsync(IPage page, string frontendBaseUrl)
    {
        await page.GotoAsync($"{frontendBaseUrl}/game-versions");
        await page.GetByLabel("Wersja", new() { Exact = true }).FillAsync(GameVersion);
        await page.GetByRole(AriaRole.Button, new() { Name = "Zarejestruj", Exact = true }).ClickAsync();
        await page.GetByText($"Zarejestrowano wersję {GameVersion}.", new() { Exact = true }).WaitForAsync(LongWait);
    }

    private async Task ImportRowsAsync(IPage page, string frontendBaseUrl)
    {
        IEnumerable<string> wayBackLines = Enumerable.Range(1, RowsPerFlow).Select(gossipId =>
            string.Create(CultureInfo.InvariantCulture, $"{WayBackFileId}||{gossipId}||Row {gossipId:00} of {WayBackToken}||NULL||NULL||1"));
        IEnumerable<string> inlineSaveLines = Enumerable.Range(1, RowsPerFlow).Select(gossipId =>
            gossipId == InlineSavePlaceholderGossipId
                ? string.Create(CultureInfo.InvariantCulture, $"{InlineSaveFileId}||{gossipId}||Row {gossipId:00} of {InlineSaveToken} keeps <--DO_NOT_TOUCH!--> here||1||1||1")
                : string.Create(CultureInfo.InvariantCulture, $"{InlineSaveFileId}||{gossipId}||Row {gossipId:00} of {InlineSaveToken}||NULL||NULL||1"));
        IEnumerable<string> saveAndNextLines = Enumerable.Range(1, RowsPerFlow).Select(gossipId =>
            string.Create(CultureInfo.InvariantCulture, $"{SaveAndNextFileId}||{gossipId}||Row {gossipId:00} of {SaveAndNextToken}||NULL||NULL||1"));
        IEnumerable<string> fillLines = Enumerable.Range(1, FillGroupRows).SelectMany(gossipId => new[]
        {
            string.Create(CultureInfo.InvariantCulture, $"{FillLayoutFileId}||{gossipId}||Spear of {FillLayoutToken}||NULL||NULL||1"),
            string.Create(CultureInfo.InvariantCulture, $"{FillFlowFileId}||{gossipId}||Spear of {FillFlowToken}||NULL||NULL||1")
        });
        string approveLayoutLine = string.Create(
            CultureInfo.InvariantCulture, $"{ApproveLayoutFileId}||1||Row 01 of {ApproveLayoutToken}||NULL||NULL||1");
        IEnumerable<string> authorColumnLines = Enumerable.Range(1, AuthorColumnRows).Select(gossipId =>
            string.Create(CultureInfo.InvariantCulture, $"{AuthorColumnFileId}||{gossipId}||Row {gossipId:00} of {AuthorColumnToken}||NULL||NULL||1"));
        string glossaryLine = string.Create(
            CultureInfo.InvariantCulture, $"{GlossaryFileId}||1||Speak with the {GlossaryToken}||NULL||NULL||1");
        // The file writes a backslash as two (ADR-0039).
        IEnumerable<string> copyTextLines = Enumerable.Range(1, RowsPerFlow).Select(gossipId =>
            gossipId == CopyTextGossipId
                ? string.Create(CultureInfo.InvariantCulture, $"{CopyTextFileId}||{gossipId}||{CopyTextEnglish.Replace(@"\", @"\\", StringComparison.Ordinal)}||1||1||1")
                : string.Create(CultureInfo.InvariantCulture, $"{CopyTextFileId}||{gossipId}||Row {gossipId:00} of {CopyTextToken}||NULL||NULL||1"));
        string historyLine = string.Create(
            CultureInfo.InvariantCulture, $"{HistoryFileId}||1||Row 01 of {HistoryToken}||NULL||NULL||1");
        IEnumerable<string> staleSaveLines = Enumerable.Range(1, StaleSaveRows).Select(gossipId =>
            string.Create(CultureInfo.InvariantCulture, $"{StaleSaveFileId}||{gossipId}||Row {gossipId:00} of {StaleSaveToken}||NULL||NULL||1"));
        IEnumerable<string> manyRowsLines = Enumerable.Range(1, ManyRows).Select(gossipId =>
            string.Create(CultureInfo.InvariantCulture, $"{ManyRowsFileId}||{gossipId}||Shield of {ManyRowsToken}||NULL||NULL||1"));
        // The catalog import names these rows as the quests' names (#369).
        IEnumerable<string> catalogLines = Enumerable.Range(1, CatalogSeed.Quests).Select(quest =>
            string.Create(CultureInfo.InvariantCulture, $"{CatalogSeed.FirstFileId + quest}||{CatalogSeed.NameGossipId}||{_catalog.NameOf(quest)}||NULL||NULL||1"));
        IEnumerable<string> fullQuestLines = _catalog.FullQuestTexts.Select(text =>
            string.Create(CultureInfo.InvariantCulture, $"{CatalogSeed.FullQuestFileId}||{text.GossipId}||{text.English}||NULL||NULL||1"));
        IEnumerable<string> walkQuestLines = _catalog.WalkQuestTexts.Select(text =>
            string.Create(CultureInfo.InvariantCulture, $"{CatalogSeed.WalkQuestFileId}||{text.GossipId}||{text.English}||NULL||NULL||1"));
        IEnumerable<string> goldenQuestLines = _catalog.GoldenQuestTexts.Select(text =>
            string.Create(CultureInfo.InvariantCulture, $"{CatalogSeed.GoldenQuestFileId}||{text.GossipId}||{text.English}||NULL||NULL||1"));
        IEnumerable<string> startPageLines = _catalog.StartPageEntries.Select(entry =>
            string.Create(CultureInfo.InvariantCulture, $"{entry.FileId}||{CatalogSeed.NameGossipId}||{entry.Name}||NULL||NULL||1"));
        string exported = string.Join(
            '\n',
            wayBackLines
                .Concat(inlineSaveLines)
                .Concat(saveAndNextLines)
                .Concat(fillLines)
                .Append(approveLayoutLine)
                .Concat(authorColumnLines)
                .Append(glossaryLine)
                .Concat(copyTextLines)
                .Append(historyLine)
                .Concat(staleSaveLines)
                .Concat(manyRowsLines)
                .Concat(catalogLines)
                .Concat(fullQuestLines)
                .Concat(walkQuestLines)
                .Concat(goldenQuestLines)
                .Concat(startPageLines));

        await page.GotoAsync($"{frontendBaseUrl}/import-export");
        await page.GetByLabel("Plik exported.txt", new() { Exact = true }).SetInputFilesAsync(new FilePayload
        {
            Name = "exported.txt",
            MimeType = "text/plain",
            Buffer = Encoding.UTF8.GetBytes(exported)
        });
        await page.GetByRole(AriaRole.Button, new() { Name = "Importuj", Exact = true }).ClickAsync();
        await page.GetByText("Import zakończony powodzeniem.", new() { Exact = true }).WaitForAsync(LongWait);
    }
}

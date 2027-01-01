using LotroKoniecDev.Frontend.Components.Pages.Translations;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.Translations;

public sealed class SendBackRowsTests
{
    private static readonly Guid First = Guid.CreateVersion7();
    private static readonly Guid Second = Guid.CreateVersion7();
    private static readonly Guid FirstRow = Guid.CreateVersion7();
    private static readonly Guid SecondRow = Guid.CreateVersion7();

    [Fact]
    public void From_ShouldKeepOnlyTheTextsWithAReasonAndKeepTheirPartsTogether()
    {
        IReadOnlyList<SendBackRow> rows = SendBackRows.From(
            new Dictionary<Guid, string> { [First] = " \r\n ", [Second] = " Literówka " },
            new Dictionary<Guid, Guid> { [First] = FirstRow, [Second] = SecondRow },
            new Dictionary<Guid, string> { [First] = "GossipId 1", [Second] = "GossipId 2" });

        // As typed: the API cleans a reason, and a refused one goes back into its field.
        rows.ShouldBe([new SendBackRow(Second, SecondRow, "GossipId 2", " Literówka ")]);
    }

    [Fact]
    public void From_APostWithNoFields_ShouldBeEmpty()
    {
        SendBackRows.From(null, null, null).ShouldBeEmpty();
    }

    [Fact]
    public void From_AHandMadePostWithOnlyAReason_ShouldNameNoRow()
    {
        IReadOnlyList<SendBackRow> rows = SendBackRows.From(new Dictionary<Guid, string> { [First] = "Powód" }, null, null);

        // The API refuses an empty row id with a 400.
        rows.ShouldBe([new SendBackRow(First, Guid.Empty, string.Empty, "Powód")]);
    }
}

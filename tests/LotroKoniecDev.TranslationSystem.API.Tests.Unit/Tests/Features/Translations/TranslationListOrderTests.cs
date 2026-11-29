using System.Linq.Expressions;
using System.Text;
using LotroKoniecDev.TranslationSystem.API.Features.Translations;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationProposalAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationProposalAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.TranslationProposalAggregate;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Features.Translations;

/// <summary>
/// The sort, the place and the "after" filter must agree (ADR-0077). These tests walk an in-memory list;
/// the integration suite walks the same list in PostgreSQL.
/// </summary>
public sealed class TranslationListOrderTests
{
    private const int FileId = 620756992;
    private const int OtherFileId = 620756993;

    private static readonly DateTimeOffset Now = new(2026, 6, 13, 0, 0, 0, TimeSpan.Zero);
    private static readonly GameVersionId VersionId = GameVersionId.Create();

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TryReadPlace_ForEveryRowOfTheList_SelectsExactlyTheRowsAfterItInTheSameOrder(bool mine)
    {
        // Arrange: three rows share one written time, as the copies of one fill do.
        TranslationListOrder order = TranslationListOrder.For(mine);
        List<TranslationReadModel> rows = order.Sort(ListWithTies().AsQueryable()).ToList();

        for (int index = 0; index < rows.Count; index++)
        {
            TranslationReadModel row = rows[index];

            // Act
            bool read = order.TryReadPlace(order.PlaceOf(row.FileId, row.GossipId, ShownWrittenAt(row)), out Expression<Func<TranslationReadModel, bool>>? isAfter);

            // Assert
            read.ShouldBeTrue();
            order.Sort(rows.AsQueryable().Where(isAfter!)).ShouldBe(rows.Skip(index + 1));
        }
    }

    [Fact]
    public void Sort_WithTheNewestWrittenFirst_ReadsTheWaitingProposalBeforeTheLiveOne()
    {
        // Arrange: the waiting proposal is the shown text when one waits (spec 0014).
        TranslationReadModel olderLiveNewerWaiting = Row(FileId, 1, Now, liveWrittenAt: Now.AddMinutes(-30));
        TranslationReadModel liveOnly = Row(FileId, 2, writtenAt: null, liveWrittenAt: Now.AddMinutes(-10));

        // Act
        List<TranslationReadModel> sorted = TranslationListOrder.NewestWrittenFirst
            .Sort(new[] { liveOnly, olderLiveNewerWaiting }.AsQueryable())
            .ToList();

        // Assert
        sorted.ShouldBe([olderLiveNewerWaiting, liveOnly]);
    }

    [Fact]
    public void TryReadPlace_WithTheNewestWrittenFirst_KeepsTheMicrosecondsOfTheWrittenTime()
    {
        // Arrange: PostgreSQL keeps microseconds, so two saves can differ by one.
        DateTimeOffset writtenAt = Now.AddTicks(123_450);
        TranslationReadModel sameTime = Row(FileId, 1, writtenAt);
        TranslationReadModel oneMicrosecondEarlier = Row(FileId, 1, writtenAt.AddTicks(-10));
        string place = TranslationListOrder.NewestWrittenFirst.PlaceOf(FileId, 1, writtenAt);

        // Act
        TranslationListOrder.NewestWrittenFirst.TryReadPlace(place, out Expression<Func<TranslationReadModel, bool>>? isAfter)
            .ShouldBeTrue();
        Func<TranslationReadModel, bool> isAfterPlace = isAfter!.Compile();

        // Assert
        isAfterPlace(sameTime).ShouldBeFalse();
        isAfterPlace(oneMicrosecondEarlier).ShouldBeTrue();
    }

    [Fact]
    public void TryReadPlace_WithTheNewestWrittenFirst_PutsALaterSaveOfTheSameRowBeforeTheOldPlace()
    {
        // Arrange: a save writes a new proposal now, so the row moves up, never after its old place.
        string oldPlace = TranslationListOrder.NewestWrittenFirst.PlaceOf(FileId, 1, Now);
        TranslationReadModel savedAgain = Row(FileId, 1, Now.AddSeconds(1));

        // Act
        TranslationListOrder.NewestWrittenFirst.TryReadPlace(oldPlace, out Expression<Func<TranslationReadModel, bool>>? isAfter)
            .ShouldBeTrue();

        // Assert
        isAfter!.Compile()(savedAgain).ShouldBeFalse();
    }

    [Theory]
    [MemberData(nameof(UnreadablePlaces))]
    public void TryReadPlace_WithAPlaceThisOrderDidNotWrite_RefusesWithoutThrowing(bool mine, string place)
    {
        // Act
        bool read = TranslationListOrder.For(mine).TryReadPlace(place, out Expression<Func<TranslationReadModel, bool>>? isAfter);

        // Assert
        read.ShouldBeFalse();
        isAfter.ShouldBeNull();
    }

    [Fact]
    public void TryReadPlace_WithAPlaceOfTheOtherOrder_Refuses()
    {
        // Arrange
        string keyPlace = TranslationListOrder.ByKey.PlaceOf(FileId, 1, Now);
        string minePlace = TranslationListOrder.NewestWrittenFirst.PlaceOf(FileId, 1, Now);

        // Act & Assert
        TranslationListOrder.NewestWrittenFirst.TryReadPlace(keyPlace, out _).ShouldBeFalse();
        TranslationListOrder.ByKey.TryReadPlace(minePlace, out _).ShouldBeFalse();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PlaceOf_WritesOnlyUrlSafeCharacters(bool mine)
    {
        // Act
        string place = TranslationListOrder.For(mine).PlaceOf(int.MinValue, long.MaxValue, DateTimeOffset.MaxValue);

        // Assert
        place.ShouldAllBe(character => char.IsAsciiLetterOrDigit(character) || character == '-' || character == '_');
    }

    public static TheoryData<bool, string> UnreadablePlaces()
    {
        TheoryData<bool, string> cases = new()
        {
            { false, "" },
            { false, "!!!not base64!!!" },
            { false, Encode("k:620756992") },
            { false, Encode("k:620756992:1:2") },
            { false, Encode("k:x:1") },
            { false, Encode("k:620756992:y") },
            { false, Encode("k:99999999999:1") },
            { false, Encode("K:620756992:1") },
            { false, new string('a', 200) },
            { false, Encode($"k:{new string('0', 100)}620756992:1") },
            { true, Encode("w:1:620756992") },
            { true, Encode("w:-1:620756992:1") },
            { true, Encode($"w:{DateTimeOffset.MaxValue.UtcTicks + 1}:620756992:1") },
            { true, Encode("w:99999999999999999999999:620756992:1") },
            { true, Encode("w: 1:620756992:1") },
            { true, Encode("w:1:620756992:1:9") },

            // The place of the "Tylko moje" order before #1384, kept by an editor tab left open across the
            // deploy: refused, so the editor offers the way back to the list (0.x, spec 0018).
            { true, Encode("m:638852256000000000:620756992:1") }
        };

        return cases;
    }

    private static string Encode(string text) =>
        Convert.ToBase64String(Encoding.UTF8.GetBytes(text)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static IEnumerable<TranslationReadModel> ListWithTies() =>
    [
        Row(OtherFileId, 3, Now.AddMinutes(5)),
        Row(FileId, 1, Now.AddMinutes(1)),
        Row(FileId, 9, Now.AddMinutes(5)),
        Row(OtherFileId, 2, Now.AddMinutes(5)),
        Row(FileId, 4, Now.AddMinutes(9)),
        Row(FileId, 2, Now)
    ];

    /// <summary>
    /// A row whose waiting proposal was written at <paramref name="writtenAt"/>, and whose live proposal, when
    /// given, at <paramref name="liveWrittenAt"/>.
    /// </summary>
    private static TranslationReadModel Row(
        int fileId, long gossipId, DateTimeOffset? writtenAt, DateTimeOffset? liveWrittenAt = null)
    {
        TranslationId id = TranslationId.Create();
        return new TranslationReadModel(
            id,
            fileId,
            gossipId,
            $"source-{gossipId}",
            null,
            null,
            "Polski tekst",
            null,
            null,
            null,
            TranslationStatus.Draft,
            VersionId,
            null,
            null,
            Now,
            Now)
        {
            WaitingProposal = writtenAt is { } waitingAt ? Proposal(id, waitingAt, TranslationProposalOutcome.Waiting) : null,
            LiveProposal = liveWrittenAt is { } liveAt ? Proposal(id, liveAt, TranslationProposalOutcome.Approved) : null
        };
    }

    private static TranslationProposalReadModel Proposal(
        TranslationId translationId, DateTimeOffset writtenAt, TranslationProposalOutcome outcome) =>
        new(
            TranslationProposalId.Create(),
            translationId,
            "Polski tekst",
            TranslatorId.Create(),
            writtenAt,
            writtenAt,
            TranslationProposalOrigin.Save,
            null,
            outcome,
            null,
            null);

    private static DateTimeOffset ShownWrittenAt(TranslationReadModel row) =>
        (row.WaitingProposal ?? row.LiveProposal)!.WrittenAt;
}

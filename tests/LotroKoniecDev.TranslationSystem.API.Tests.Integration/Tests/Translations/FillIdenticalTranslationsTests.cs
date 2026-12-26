using System.Data.Common;
using System.Diagnostics;
using System.Globalization;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using LotroKoniecDev.SharedKernel.Authorization;
using LotroKoniecDev.SharedKernel.StronglyTypedIds;
using LotroKoniecDev.Tests.Shared;
using LotroKoniecDev.TranslationSystem.API.Features.TranslationFiles;
using LotroKoniecDev.TranslationSystem.API.Features.Translations;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Constants;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Npgsql;
using Xunit.Abstractions;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.Translations;

/// <summary>
/// The copy of one text into every row with the same English and no approved translation (#1587, #1648,
/// spec 0019) against real PostgreSQL: the row query, the one transaction, the permits and their hand-back.
/// </summary>
[Collection("TranslationApi")]
public sealed class FillIdenticalTranslationsTests : IAsyncLifetime
{
    private const int FileId = 620756997;
    private const string SourceText = "Wooden Spear[E]";
    private const string Polish = "Drewniana włócznia";
    private const string FileRoute = "/api/v1/translation-files/pl";
    private static readonly DateTimeOffset Now = new(2026, 11, 27, 0, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    // ILogger<T> writes a nested type with a dot, where Type.FullName has a plus.
    private static readonly string HandlerLogCategory =
        typeof(FillIdenticalTranslations.Handler).FullName!.Replace('+', '.');

    private readonly TranslationSystemApiFactory _factory;
    private readonly Dictionary<TranslationId, Func<ApplicationWriteDbContext, Translation, Task>> _seedSteps = [];
    private readonly ITestOutputHelper _output;
    private readonly CapturingLoggerFactory _loggerFactory = new();
    private GameVersionId _versionId;
    private TranslatorId _seederId;

    public async Task InitializeAsync()
    {
        // CASCADE through Translators also empties the budget table.
        await _factory.ResetDatabaseAsync(
            "TRUNCATE translation.\"Translations\", translation.\"GameVersions\", translation.\"TranslationArtifacts\", translation.\"Translators\" CASCADE;");

        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();

        GameVersion gameVersion = GameVersion.Create(LotroNotationVersion.Create("48.0").Value, Now, []).Value;
        dbContext.GameVersions.Add(gameVersion);

        Translator seeder = Translator.Create(
            IdentityId.Create(), DisplayName.Create("Seed Author").Value, email: null, Now).Value;
        dbContext.Translators.Add(seeder);

        await dbContext.SaveChangesAsync();
        _versionId = gameVersion.Id;
        _seederId = seeder.Id;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Fill_OnARowWithEmptyTwins_ShouldSaveTheRowAndEveryTwinAsADraftOfTheCaller()
    {
        // Arrange
        Translation row = Row(1);
        await SeedAsync(row, Row(2), Row(3), Row(4, source: "Dwarf[D]"));
        Guid subject = Guid.NewGuid();
        using HttpClient client = Client(_factory, AuthConstants.Roles.Translator, subject);

        // Act
        HttpResponseMessage response = await FillAsync(client, row.Id, Polish);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        FillIdenticalTranslationsResponse body = (await response.Content.ReadFromJsonAsync<FillIdenticalTranslationsResponse>(JsonOptions))!;
        body.FilledCount.ShouldBe(2);
        body.TranslationSaved.ShouldBeTrue();
        body.Translation.TranslatedText.ShouldBe(Polish);
        body.Translation.Status.ShouldBe(TranslationStatus.Draft);

        TranslatorId caller = await TranslatorIdOfAsync(_factory, subject);
        IReadOnlyList<Translation> stored = await ReadRowsAsync();
        stored.Where(translation => translation.FragmentKey.GossipId is 1 or 2 or 3)
            .ShouldAllBe(translation => translation.TranslatedText == Polish
                && translation.Status == TranslationStatus.Draft
                && translation.SubmittedById == caller);
        stored.Single(translation => translation.FragmentKey.GossipId == 4).TranslatedText.ShouldBeNull();
    }

    [Fact]
    public async Task Fill_OnARowACatalogEntryUses_ShouldReturnItsMemberships()
    {
        // Arrange: the twin belongs to another entry, which is not a membership of the asked row.
        Translation row = Row(1);
        await SeedAsync(row, Row(2));
        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
            await dbContext.SeedCatalogEntryAsync(CatalogKind.Quest, 1879048439, "Spears", [("Objective", 1, FileId, 1)]);
            await dbContext.SeedCatalogEntryAsync(CatalogKind.Quest, 1879048440, "More Spears", [("Objective", 1, FileId, 2)]);
        }

        // Act
        HttpResponseMessage response = await FillAsync(TranslatorClient(), row.Id, Polish);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        FillIdenticalTranslationsResponse body = (await response.Content.ReadFromJsonAsync<FillIdenticalTranslationsResponse>(JsonOptions))!;
        body.Translation.Memberships.Select(membership => membership.Did).ShouldBe([1879048439]);
    }

    [Fact]
    public async Task Fill_ShouldChangeOnlyTheLiveRowsWithTheSameTextAndArgsAndNoApprovedTranslation()
    {
        // Arrange: an empty twin and a draft, and one row of every kind that must stay as it is.
        Translation row = Row(1);
        Translation approvedWithAWaitingCorrection = Row(5, polish: "Zatwierdzona włócznia", approve: true);
        Translation needsReviewWithAWaitingText = NeedsReviewRow(7, "Stara włócznia");
        await SeedAsync(
            row,
            Row(2),
            Row(3, polish: "Inna włócznia"),
            Row(4, polish: "Zatwierdzona włócznia", approve: true),
            approvedWithAWaitingCorrection,
            NeedsReviewRow(6, "Stara włócznia"),
            needsReviewWithAWaitingText,
            Row(8, removed: true),
            Row(9, polish: "Usunięta włócznia", removed: true),
            Row(10, argsOrder: "1", argsId: "1"),
            Row(11, polish: "Inna włócznia", argsOrder: "1", argsId: "1"),
            Row(12, source: "Wooden Spear[n]"),
            Row(13, source: "Wooden Spear[n]", polish: "Inna włócznia"),
            Row(14, source: "wooden spear[E]"));
        await AddWaitingProposalAsync(approvedWithAWaitingCorrection.Id, "Poprawiona włócznia");
        await AddWaitingProposalAsync(needsReviewWithAWaitingText.Id, "Poprawiona włócznia");
        IReadOnlyList<Translation> before = await ReadRowsAsync();

        // Act
        HttpResponseMessage response = await FillAsync(TranslatorClient(), row.Id, Polish);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<FillIdenticalTranslationsResponse>(JsonOptions))!.FilledCount.ShouldBe(2);
        IReadOnlyList<Translation> after = await ReadRowsAsync();
        after.Where(translation => translation.FragmentKey.GossipId is 1 or 2 or 3)
            .ShouldAllBe(translation => translation.TranslatedText == Polish && translation.Status == TranslationStatus.Draft);
        after.Where(translation => translation.FragmentKey.GossipId > 3).Select(StateOf)
            .ShouldBe(before.Where(translation => translation.FragmentKey.GossipId > 3).Select(StateOf));
    }

    [Fact]
    public async Task Fill_OverDraftsOfSomeoneElse_ShouldReplaceEachWaitingProposalAndKeepItInTheHistory()
    {
        // Arrange: one save replaces this row's own draft and two others next to two empty rows, so the
        // database must see every "replaced" before the new waiting proposals (ADR-0078 §4).
        Translation row = Row(1, polish: "Stara włócznia");
        Translation[] drafts = [Row(3, polish: "Inna włócznia"), Row(5, polish: "Cudza włócznia")];
        await SeedAsync(row, Row(2), drafts[0], Row(4), drafts[1]);
        IReadOnlyList<TranslationProposal> seeded = await ReadProposalsAsync();
        Guid subject = Guid.NewGuid();
        using HttpClient client = Client(_factory, AuthConstants.Roles.Translator, subject);

        // Act
        HttpResponseMessage response = await FillAsync(client, row.Id, Polish);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<FillIdenticalTranslationsResponse>(JsonOptions))!.FilledCount.ShouldBe(4);
        TranslatorId caller = await TranslatorIdOfAsync(_factory, subject);
        IReadOnlyList<Translation> stored = await ReadRowsAsync();
        IReadOnlyList<TranslationProposal> proposals = await ReadProposalsAsync();
        stored.ShouldAllBe(translation => translation.TranslatedText == Polish
            && translation.Status == TranslationStatus.Draft
            && translation.SubmittedById == caller);

        List<TranslationProposal> replaced = proposals
            .Where(proposal => seeded.Any(old => old.Id == proposal.Id))
            .ToList();
        replaced.Count.ShouldBe(3);
        replaced.ShouldAllBe(old => old.Outcome == TranslationProposalOutcome.Replaced && old.AuthorId == _seederId);
        replaced.Select(old => old.Text.Value).ShouldBe(
            ["Stara włócznia", "Inna włócznia", "Cudza włócznia"], ignoreOrder: true);

        TranslationProposalId savedId = stored.Single(translation => translation.Id == row.Id).WaitingProposalId!.Value;
        List<TranslationProposal> copies = proposals
            .Where(proposal => proposal.Origin is TranslationProposalOrigin.IdenticalTextCopy)
            .ToList();
        copies.Select(copy => copy.TranslationId).ShouldBe(
            stored.Where(translation => translation.Id != row.Id).Select(translation => translation.Id), ignoreOrder: true);
        copies.ShouldAllBe(copy => copy.CopiedFromProposalId == savedId
            && copy.AuthorId == caller
            && copy.Outcome == TranslationProposalOutcome.Waiting);
        (await CountPermitsAsync()).ShouldBe((5, 3));
    }

    [Fact]
    public async Task Fill_WhenADraftAlreadyHoldsTheStoredFormOfTheText_ShouldLeaveItAndSpendNoPermitOnIt()
    {
        // Arrange: the typed text carries a character and a line break that the save removes. The compare is
        // exact, so a draft that differs only in a capital letter is another text.
        Translation row = Row(1);
        await SeedAsync(row, Row(2, polish: Polish), Row(3, polish: "drewniana włócznia"));
        Translation sameBefore = (await ReadRowsAsync()).Single(translation => translation.FragmentKey.GossipId == 2);

        // Act
        HttpResponseMessage response = await FillAsync(TranslatorClient(), row.Id, Polish + "\u0007\r\n");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<FillIdenticalTranslationsResponse>(JsonOptions))!.FilledCount.ShouldBe(1);
        IReadOnlyList<Translation> stored = await ReadRowsAsync();
        stored.ShouldAllBe(translation => translation.TranslatedText == Polish);
        StateOf(stored.Single(translation => translation.FragmentKey.GossipId == 2)).ShouldBe(StateOf(sameBefore));
        (await CountPermitsAsync()).ShouldBe((2, 1));
    }

    [Fact]
    public async Task Fill_WithTheTextAnApprovedRowAlreadyHas_ShouldKeepItApprovedTakeNoOverwriteAndFillTheEmptyRows()
    {
        // Arrange: the normal use, from a row that is already translated. The trailing line break is what
        // the save removes, so the text is the same.
        Translation row = Row(1, polish: Polish, approve: true);
        await SeedAsync(row, Row(2), Row(3));

        // Act
        HttpResponseMessage response = await FillAsync(TranslatorClient(), row.Id, Polish + "\n");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        FillIdenticalTranslationsResponse body = (await response.Content.ReadFromJsonAsync<FillIdenticalTranslationsResponse>(JsonOptions))!;
        body.TranslationSaved.ShouldBeFalse();
        body.FilledCount.ShouldBe(2);
        body.Translation.Status.ShouldBe(TranslationStatus.Approved);
        (await ReadRowsAsync()).Where(translation => translation.FragmentKey.GossipId is 2 or 3)
            .ShouldAllBe(translation => translation.TranslatedText == Polish && translation.Status == TranslationStatus.Draft);
        (await CountPermitsAsync()).ShouldBe((2, 0));
    }

    [Fact]
    public async Task Fill_FromAnApprovedRow_ShouldNotChangeTheGameFile()
    {
        // Arrange
        Translation row = Row(1, polish: Polish, approve: true);
        await SeedAsync(row, Row(2), Row(3));
        await RebuildArtifactAsync();
        HttpResponseMessage before = await _factory.CreateClient().GetAsync(FileRoute);
        string fileBefore = await before.Content.ReadAsStringAsync();

        // Act
        HttpResponseMessage response = await FillAsync(TranslatorClient(), row.Id, Polish);
        await WaitForRebuildsAsync();
        HttpResponseMessage after = await _factory.CreateClient().GetAsync(FileRoute);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        after.Headers.ETag.ShouldBe(before.Headers.ETag);
        (await after.Content.ReadAsStringAsync()).ShouldBe(fileBefore);
    }

    [Fact]
    public async Task Fill_WithANewTextOnAnApprovedRow_ShouldKeepTheLiveTextInTheGameFile()
    {
        // Arrange: every write of a fill is a waiting proposal (spec 0014), so even a rebuild keeps the file.
        Translation row = Row(1, polish: "Stara włócznia", approve: true);
        await SeedAsync(row, Row(2), Row(3, polish: "Inna włócznia"));
        await RebuildArtifactAsync();
        string fileBefore = await (await _factory.CreateClient().GetAsync(FileRoute)).Content.ReadAsStringAsync();

        // Act
        HttpResponseMessage response = await FillAsync(TranslatorClient(), row.Id, Polish);
        await WaitForRebuildsAsync();
        await RebuildArtifactAsync();
        string fileAfter = await (await _factory.CreateClient().GetAsync(FileRoute)).Content.ReadAsStringAsync();

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        FillIdenticalTranslationsResponse body = (await response.Content.ReadFromJsonAsync<FillIdenticalTranslationsResponse>(JsonOptions))!;
        body.Translation.Status.ShouldBe(TranslationStatus.Approved);
        body.Translation.TranslatedText.ShouldBe("Stara włócznia");
        body.Translation.WaitingProposal.ShouldNotBeNull().Text.ShouldBe(Polish);
        fileAfter.ShouldBe(fileBefore);
    }

    [Fact]
    public async Task Fill_ShouldWriteEachCopyAsAWaitingProposalLinkedToTheProposalItCopies()
    {
        // Arrange: each copy waits for approval like a normal save (owner decision of 2026-11-27 on #378).
        Translation row = Row(1);
        await SeedAsync(row, Row(2), Row(3));

        // Act
        HttpResponseMessage response = await FillAsync(TranslatorClient(), row.Id, Polish);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        IReadOnlyList<Translation> stored = await ReadRowsAsync();
        IReadOnlyList<TranslationProposal> proposals = await ReadProposalsAsync();
        TranslationProposal saved = proposals.Single(proposal => proposal.Id == stored.Single(r => r.Id == row.Id).WaitingProposalId);
        saved.Origin.ShouldBe(TranslationProposalOrigin.Save);
        proposals.Where(proposal => proposal.Origin is TranslationProposalOrigin.IdenticalTextCopy)
            .ShouldAllBe(copy => copy.CopiedFromProposalId == saved.Id
                && copy.Outcome == TranslationProposalOutcome.Waiting
                && copy.AuthorId == saved.AuthorId);
        proposals.Count(proposal => proposal.Origin is TranslationProposalOrigin.IdenticalTextCopy).ShouldBe(2);
    }

    [Fact]
    public async Task Fill_WithTheWaitingTextTheFormShows_ShouldAddNoProposalToThisRowAndTakeNoOverwrite()
    {
        // Arrange: the editor's form shows the waiting proposal, not the live text (spec 0014, spec 0019).
        Translation row = Row(1, polish: "Stara włócznia", approve: true);
        await SeedAsync(row, Row(2));
        await AddWaitingProposalAsync(row.Id, Polish);

        // Act
        HttpResponseMessage response = await FillAsync(TranslatorClient(), row.Id, Polish);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        FillIdenticalTranslationsResponse body = (await response.Content.ReadFromJsonAsync<FillIdenticalTranslationsResponse>(JsonOptions))!;
        body.TranslationSaved.ShouldBeFalse();
        body.FilledCount.ShouldBe(1);
        (await ReadProposalsAsync()).Count(proposal => proposal.TranslationId == row.Id).ShouldBe(2);
        (await CountPermitsAsync()).ShouldBe((1, 0));
    }

    [Fact]
    public async Task SameSourceText_WhenAnEmptyTwinHasAStampThatDiffersFromItsLastChange_ShouldCountIt()
    {
        // Arrange: the stamp columns stay in the database until #1625 drops them, and nothing reads them.
        Translation row = Row(1, polish: Polish);
        Translation twin = Row(2);
        await SeedAsync(row, twin);
        await _factory.SetProposalStampAsync(twin.Id.Value, Now.AddHours(-1));

        // Act
        SameSourceTextTranslationsResponse panel = (await TranslatorClient().GetFromJsonAsync<SameSourceTextTranslationsResponse>(
            $"/api/v1/translations/{row.Id.Value}/same-source-text", JsonOptions))!;

        // Assert
        panel.FillableIdenticalCount.ShouldBe(1);
    }

    [Fact]
    public async Task Fill_WhenTheRowAndItsEmptyTwinHaveAStampThatDiffersFromTheirLastChange_ShouldFillTheTwin()
    {
        // Arrange
        Translation row = Row(1, polish: Polish);
        Translation twin = Row(2);
        await SeedAsync(row, twin);
        await _factory.SetProposalStampAsync(row.Id.Value, Now.AddHours(-1));
        await _factory.SetProposalStampAsync(twin.Id.Value, Now.AddHours(-1));

        // Act
        HttpResponseMessage response = await FillAsync(TranslatorClient(), row.Id, "Nowa włócznia");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<FillIdenticalTranslationsResponse>(JsonOptions))!.FilledCount.ShouldBe(1);
        (await ReadRowsAsync()).Single(translation => translation.FragmentKey.GossipId == 2).TranslatedText.ShouldBe("Nowa włócznia");
    }

    [Theory]
    [InlineData("Nowa włócznia", 3, 1)]
    [InlineData("Stara włócznia", 2, 0)]
    public async Task Fill_AsAPlainTranslator_ShouldSpendOnePermitPerSavedRow(
        string typedText,
        int expectedPermits,
        int expectedOverwrites)
    {
        // Arrange: only this row has Polish, so only its own save is an overwrite.
        Translation row = Row(1, polish: "Stara włócznia");
        await SeedAsync(row, Row(2), Row(3));

        // Act
        HttpResponseMessage response = await FillAsync(TranslatorClient(), row.Id, typedText);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await CountPermitsAsync()).ShouldBe((expectedPermits, expectedOverwrites));
    }

    [Fact]
    public async Task Fill_WhenTheCopyDoesNotFitTheSaveLimit_ShouldRefuseWithTheSaveCodeChangeNoRowAndLeaveNoPermit()
    {
        // Arrange: three saves needed, two allowed.
        Translation row = Row(1);
        await SeedAsync(row, Row(2), Row(3));
        await using WebApplicationFactory<Program> host = CreateHost(saveLimit: 2);
        using HttpClient client = Client(host, AuthConstants.Roles.Translator, Guid.NewGuid());

        // Act
        HttpResponseMessage response = await FillAsync(client, row.Id, Polish);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        (await ReadErrorCodeAsync(response)).ShouldBe("Translations.SaveBudgetExhausted");
        (await ReadRowsAsync()).ShouldAllBe(translation => translation.TranslatedText == null);
        (await CountPermitsAsync()).ShouldBe((0, 0));
    }

    [Fact]
    public async Task Fill_WhenTheDraftsDoNotFitTheOverwriteLimit_ShouldRefuseWithTheOverwriteCodeAndChangeNoRow()
    {
        // Arrange: two drafts to replace and one overwrite allowed. The save limit has room for every row, and
        // the refusal comes before a permit is written (ADR-0072 amendment of 2026-12-24).
        Translation row = Row(1);
        await SeedAsync(row, Row(2), Row(3, polish: "Inna włócznia"), Row(4, polish: "Cudza włócznia"));
        CountPermitInserts interceptor = new();
        await using WebApplicationFactory<Program> host = CreateHost(saveLimit: 100, overwriteLimit: 1, interceptor: interceptor);
        using HttpClient client = Client(host, AuthConstants.Roles.Translator, Guid.NewGuid());

        // Act
        HttpResponseMessage response = await FillAsync(client, row.Id, Polish);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        (await ReadErrorCodeAsync(response)).ShouldBe("Translations.OverwriteBudgetExhausted");
        (await ReadRowsAsync()).Select(translation => translation.TranslatedText)
            .ShouldBe([null, null, "Inna włócznia", "Cudza włócznia"]);
        interceptor.Inserts.ShouldBe(0);
        (await CountPermitsAsync()).ShouldBe((0, 0));
    }

    [Fact]
    public async Task Fill_WithMoreEmptyRowsThanTheOverwriteLimit_ShouldCountOnlyTheDraftsAgainstIt()
    {
        // Arrange: two empty twins and one draft, with one overwrite allowed. An empty row takes no overwrite
        // permit, so the first count must not take it for a draft.
        Translation row = Row(1);
        await SeedAsync(row, Row(2), Row(3), Row(4, polish: "Inna włócznia"));
        await using WebApplicationFactory<Program> host = CreateHost(saveLimit: 100, overwriteLimit: 1);
        using HttpClient client = Client(host, AuthConstants.Roles.Translator, Guid.NewGuid());

        // Act
        HttpResponseMessage response = await FillAsync(client, row.Id, Polish);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ReadRowsAsync()).ShouldAllBe(translation => translation.TranslatedText == Polish);
        (await CountPermitsAsync()).ShouldBe((4, 1));
    }

    [Fact]
    public async Task Fill_ThatCannotFit_ShouldBeRefusedWithoutWritingAPermit()
    {
        // Arrange: a refused fill must stay cheap however large its group, because a client can send it again
        // and again (ADR-0072 amendment of 2026-11-27).
        Translation row = Row(1);
        await SeedAsync(row, Row(2), Row(3), Row(4));
        CountPermitInserts interceptor = new();
        await using WebApplicationFactory<Program> host = CreateHost(saveLimit: 3, interceptor: interceptor);
        using HttpClient client = Client(host, AuthConstants.Roles.Translator, Guid.NewGuid());

        // Act
        HttpResponseMessage response = await FillAsync(client, row.Id, Polish);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.TooManyRequests);
        interceptor.Inserts.ShouldBe(0);
        (await CountPermitsAsync()).ShouldBe((0, 0));
    }

    [Theory]
    [InlineData(AuthConstants.Roles.Admin)]
    [InlineData(AuthConstants.Roles.Reviewer)]
    public async Task Fill_AsAnAdminOrAReviewer_ShouldNeitherBeRefusedNorSpendTheBudget(string role)
    {
        // Arrange: a limit of one save would refuse a plain translator.
        Translation row = Row(1);
        await SeedAsync(row, Row(2), Row(3));
        await using WebApplicationFactory<Program> host = CreateHost(saveLimit: 1);
        using HttpClient client = role == AuthConstants.Roles.Reviewer
            ? ReviewerClient(host, Guid.NewGuid())
            : Client(host, role, Guid.NewGuid());

        // Act
        HttpResponseMessage response = await FillAsync(client, row.Id, Polish);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ReadRowsAsync()).ShouldAllBe(translation => translation.TranslatedText == Polish);
        (await CountPermitsAsync()).ShouldBe((0, 0));
    }

    [Fact]
    public async Task Fill_WhenOnlyApprovedRowsAreLeft_ShouldSaveTheRowAloneAndReportNoFilledRow()
    {
        // Arrange
        Translation row = Row(1);
        await SeedAsync(row, Row(2, polish: "Inna włócznia", approve: true));

        // Act
        HttpResponseMessage response = await FillAsync(TranslatorClient(), row.Id, Polish);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        FillIdenticalTranslationsResponse body = (await response.Content.ReadFromJsonAsync<FillIdenticalTranslationsResponse>(JsonOptions))!;
        body.FilledCount.ShouldBe(0);
        body.TranslationSaved.ShouldBeTrue();
        (await ReadRowsAsync()).Select(translation => translation.TranslatedText).ShouldBe([Polish, "Inna włócznia"]);
    }

    [Fact]
    public async Task Fill_WhenEveryRowAlreadyHoldsTheText_ShouldWriteNothingAndSpendNothing()
    {
        // Arrange: a second press after a fill, because the panel still offers the drafts.
        Translation row = Row(1, polish: Polish);
        await SeedAsync(row, Row(2, polish: Polish));

        // Act
        HttpResponseMessage response = await FillAsync(TranslatorClient(), row.Id, Polish);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        FillIdenticalTranslationsResponse body = (await response.Content.ReadFromJsonAsync<FillIdenticalTranslationsResponse>(JsonOptions))!;
        body.FilledCount.ShouldBe(0);
        body.TranslationSaved.ShouldBeFalse();
        (await ReadRowsAsync()).ShouldAllBe(translation => translation.UpdatedAt == Now);
        (await CountPermitsAsync()).ShouldBe((0, 0));
    }

    [Fact]
    public async Task Fill_WhenSomeoneSavedThisRowAfterThePageLoad_ShouldReturn412ChangeNoRowAndLeaveNoPermit()
    {
        // Arrange (#1589)
        Translation row = Row(1);
        await SeedAsync(row, Row(2));
        string? pageTag = await _factory.ShownTextTagAsync(row.Id);
        (await TranslatorClient().SaveTranslatedTextAsync(_factory, FileId, 1, "Cudza włócznia"))
            .StatusCode.ShouldBe(HttpStatusCode.OK);
        (int Saves, int Overwrites) permitsBefore = await CountPermitsAsync();

        // Act
        HttpResponseMessage response = await FillAsync(TranslatorClient(), row.Id, Polish, pageTag);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.PreconditionFailed);
        (await ReadErrorCodeAsync(response)).ShouldBe("Translations.StaleText");
        (await ReadRowsAsync()).Select(translation => translation.TranslatedText).ShouldBe(["Cudza włócznia", null]);
        (await CountPermitsAsync()).ShouldBe(permitsBefore);
    }

    [Fact]
    public async Task Fill_WhenSomeoneSavedTheSameTextInThisRow_ShouldStillFillTheEmptyRows()
    {
        // Arrange
        Translation row = Row(1);
        await SeedAsync(row, Row(2));
        string? pageTag = await _factory.ShownTextTagAsync(row.Id);
        (await TranslatorClient().SaveTranslatedTextAsync(_factory, FileId, 1, Polish)).StatusCode.ShouldBe(HttpStatusCode.OK);

        // Act
        HttpResponseMessage response = await FillAsync(TranslatorClient(), row.Id, Polish, pageTag);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        FillIdenticalTranslationsResponse body = (await response.Content.ReadFromJsonAsync<FillIdenticalTranslationsResponse>(JsonOptions))!;
        body.TranslationSaved.ShouldBeFalse();
        body.FilledCount.ShouldBe(1);
        (await ReadRowsAsync()).ShouldAllBe(translation => translation.TranslatedText == Polish);
    }

    [Fact]
    public async Task Fill_WithNoTextTag_ShouldReturn428AndChangeNoRow()
    {
        // Arrange
        Translation row = Row(1);
        await SeedAsync(row, Row(2));

        // Act
        HttpResponseMessage response = await FillAsync(TranslatorClient(), row.Id, Polish, textTag: null);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.PreconditionRequired);
        (await ReadErrorCodeAsync(response)).ShouldBe("Translations.TextTagRequired");
        (await ReadRowsAsync()).ShouldAllBe(translation => translation.TranslatedText == null);
        (await CountPermitsAsync()).ShouldBe((0, 0));
    }

    [Fact]
    public async Task Fill_WhenATwinWasApprovedAfterThePanelWasRead_ShouldLeaveItAndCountOnlyTheRealRows()
    {
        // Arrange: the panel counts three rows to fill, then an admin approves one of them.
        Translation row = Row(1);
        Translation approvedLater = Row(3, polish: "Cudza włócznia");
        await SeedAsync(row, Row(2), approvedLater, Row(4));
        using HttpClient client = TranslatorClient();
        SameSourceTextTranslationsResponse panel = (await client.GetFromJsonAsync<SameSourceTextTranslationsResponse>(
            $"/api/v1/translations/{row.Id.Value}/same-source-text", JsonOptions))!;
        await ApproveWaitingAsync(approvedLater.Id);

        // Act
        HttpResponseMessage response = await FillAsync(client, row.Id, Polish);

        // Assert
        panel.FillableIdenticalCount.ShouldBe(3);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<FillIdenticalTranslationsResponse>(JsonOptions))!.FilledCount.ShouldBe(2);
        IReadOnlyList<Translation> stored = await ReadRowsAsync();
        stored.Select(translation => translation.TranslatedText).ShouldBe([Polish, Polish, "Cudza włócznia", Polish]);
        stored[2].Status.ShouldBe(TranslationStatus.Approved);
        stored[2].WaitingProposalId.ShouldBeNull();
    }

    [Fact]
    public async Task Fill_WhenATwinGotADraftAfterThePanelWasRead_ShouldReplaceIt()
    {
        // Arrange (owner decision 1 of 2026-12-05 on #1648: a draft by any author).
        Translation row = Row(1);
        await SeedAsync(row, Row(2), Row(3));
        using HttpClient client = TranslatorClient();
        await client.GetFromJsonAsync<SameSourceTextTranslationsResponse>(
            $"/api/v1/translations/{row.Id.Value}/same-source-text", JsonOptions);
        HttpResponseMessage otherSave = await TranslatorClient().SaveTranslatedTextAsync(_factory, FileId, 3, "Cudza włócznia");

        // Act
        HttpResponseMessage response = await FillAsync(client, row.Id, Polish);

        // Assert
        otherSave.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<FillIdenticalTranslationsResponse>(JsonOptions))!.FilledCount.ShouldBe(2);
        (await ReadRowsAsync()).ShouldAllBe(translation => translation.TranslatedText == Polish);
        (await ReadProposalsAsync()).Single(proposal => proposal.Text.Value == "Cudza włócznia")
            .Outcome.ShouldBe(TranslationProposalOutcome.Replaced);
    }

    [Fact]
    public async Task Fill_WhenAParallelSaveChangesATwinFirst_ShouldAnswer409ChangeNoRowAndLeaveNoPermit()
    {
        // Arrange: another connection saves twin 3 after the fill loaded it and before its write.
        Translation row = Row(1);
        await SeedAsync(row, Row(2), Row(3), Row(4));
        SaveTwinBeforeTheFillWrites interceptor = new(FileId, gossipId: 3, "Cudza włócznia");
        await using WebApplicationFactory<Program> host = CreateHost(saveLimit: 1_000, interceptor: interceptor);
        using HttpClient client = Client(host, AuthConstants.Roles.Translator, Guid.NewGuid());

        // Act
        HttpResponseMessage response = await FillAsync(client, row.Id, Polish);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await ReadErrorCodeAsync(response)).ShouldBe("Db.ConcurrencyConflict");
        (await ReadRowsAsync()).Select(translation => translation.TranslatedText)
            .ShouldBe([null, null, "Cudza włócznia", null]);
        (await CountPermitsAsync()).ShouldBe((0, 0));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Fill_WhenADraftIsApprovedOrSavedInParallel_ShouldAnswer409ChangeNoRowAndLeaveNoPermit(bool approved)
    {
        // Arrange: the fill loaded draft 3, then an approve or another save commits before the fill's write.
        // The approve is caught by the row's own version, the save by the one-waiting index (ADR-0078 §6).
        Translation row = Row(1);
        Translation draft = Row(3, polish: "Cudza włócznia");
        await SeedAsync(row, Row(2), draft, Row(4, polish: "Inna włócznia"));
        ChangeTwinBeforeTheFillWrites interceptor = new(
            gossipId: 3,
            () => approved ? ApproveWaitingAsync(draft.Id) : AddWaitingProposalAsync(draft.Id, "Nowsza włócznia"));
        await using WebApplicationFactory<Program> host = CreateHost(saveLimit: 1_000, interceptor: interceptor);
        using HttpClient client = Client(host, AuthConstants.Roles.Translator, Guid.NewGuid());

        // Act
        HttpResponseMessage response = await FillAsync(client, row.Id, Polish);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Conflict);
        (await ReadErrorCodeAsync(response)).ShouldBe("Db.ConcurrencyConflict");
        IReadOnlyList<Translation> stored = await ReadRowsAsync();
        stored.Select(translation => translation.TranslatedText)
            .ShouldBe([null, null, approved ? "Cudza włócznia" : "Nowsza włócznia", "Inna włócznia"]);
        stored[2].Status.ShouldBe(approved ? TranslationStatus.Approved : TranslationStatus.Draft);
        (await ReadProposalsAsync()).ShouldNotContain(proposal => proposal.Text.Value == Polish);
        (await CountPermitsAsync()).ShouldBe((0, 0));
        HandlerEntries(EventIds.TranslationOverwritten).ShouldBeEmpty();
    }

    [Fact]
    public async Task Fill_WhenTheCommitLandsButItsAnswerIsLost_ShouldCountTheFillAsDoneAndKeepItsPermits()
    {
        // Arrange
        Translation row = Row(1);
        await SeedAsync(row, Row(2), Row(3));
        LoseTheFirstCommit interceptor = new(afterTheCommit: true, WritesTranslations);
        await using WebApplicationFactory<Program> host = CreateHost(saveLimit: 1_000, interceptor: interceptor);
        using HttpClient client = Client(host, AuthConstants.Roles.Translator, Guid.NewGuid());

        // Act
        HttpResponseMessage response = await FillAsync(client, row.Id, Polish);

        // Assert
        interceptor.Commits.ShouldBe(1);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<FillIdenticalTranslationsResponse>(JsonOptions))!.FilledCount.ShouldBe(2);
        (await ReadRowsAsync()).ShouldAllBe(translation => translation.TranslatedText == Polish);
        (await CountPermitsAsync()).ShouldBe((3, 0));
    }

    [Fact]
    public async Task Fill_WhenTheCommitFailsBeforeItLands_ShouldRunTheSaveAgainOnce()
    {
        // Arrange
        Translation row = Row(1);
        await SeedAsync(row, Row(2), Row(3));
        LoseTheFirstCommit interceptor = new(afterTheCommit: false, WritesTranslations);
        await using WebApplicationFactory<Program> host = CreateHost(saveLimit: 1_000, interceptor: interceptor);
        using HttpClient client = Client(host, AuthConstants.Roles.Translator, Guid.NewGuid());

        // Act
        HttpResponseMessage response = await FillAsync(client, row.Id, Polish);

        // Assert
        interceptor.Commits.ShouldBe(2);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ReadRowsAsync()).ShouldAllBe(translation => translation.TranslatedText == Polish);
        (await CountPermitsAsync()).ShouldBe((3, 0));
    }

    [Fact]
    public async Task Fill_WithADifferentPlaceholderCountThanTheEnglish_ShouldReturn400AndLeaveNoTrace()
    {
        // Arrange
        Translation row = Row(1, source: "Talk to <--DO_NOT_TOUCH!-->");
        await SeedAsync(row, Row(2, source: "Talk to <--DO_NOT_TOUCH!-->"));

        // Act
        HttpResponseMessage response = await FillAsync(TranslatorClient(), row.Id, "Porozmawiaj z kimś");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ReadErrorCodeAsync(response)).ShouldBe("TranslationEntity.TranslatedText.PlaceholderCountMismatch");
        (await ReadRowsAsync()).ShouldAllBe(translation => translation.TranslatedText == null);
        (await CountPermitsAsync()).ShouldBe((0, 0));
    }

    [Fact]
    public async Task Fill_FromARowWithArgs_ShouldMatchBothArgsColumnsExactly()
    {
        // Arrange: only the twin with both columns equal is the same source; one column off is another text.
        Translation row = Row(1, argsOrder: "1-2", argsId: "1-2");
        await SeedAsync(
            row,
            Row(2, argsOrder: "1-2", argsId: "1-2"),
            Row(3, argsOrder: "1-2", argsId: null),
            Row(4, argsOrder: null, argsId: "1-2"),
            Row(5, argsOrder: "2-1", argsId: "1-2"),
            Row(6, argsOrder: "1-2", argsId: "2-1"),
            Row(7));

        // Act
        HttpResponseMessage response = await FillAsync(TranslatorClient(), row.Id, Polish);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<FillIdenticalTranslationsResponse>(JsonOptions))!.FilledCount.ShouldBe(1);
        (await ReadRowsAsync()).Select(translation => translation.TranslatedText)
            .ShouldBe([Polish, Polish, null, null, null, null, null]);
    }

    [Fact]
    public async Task Fill_WithATextAtTheDatLimit_ShouldFillEveryRow()
    {
        // Arrange
        Translation row = Row(1);
        await SeedAsync(row, Row(2));
        string atLimit = new('ż', DatFormatConstants.MaxTranslatedTextLength);

        // Act
        HttpResponseMessage response = await FillAsync(TranslatorClient(), row.Id, atLimit);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ReadRowsAsync()).ShouldAllBe(translation => translation.TranslatedText == atLimit);
    }

    [Fact]
    public async Task Fill_WithATextOneAboveTheDatLimit_ShouldReturn400AndLeaveNoTrace()
    {
        // Arrange: the patcher could not write any of the rows (#598, ADR-0043).
        Translation row = Row(1);
        await SeedAsync(row, Row(2));

        // Act
        HttpResponseMessage response = await FillAsync(
            TranslatorClient(), row.Id, new string('ż', DatFormatConstants.MaxTranslatedTextLength + 1));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ReadErrorCodeAsync(response)).ShouldBe("Translations.Validation");
        (await ReadRowsAsync()).ShouldAllBe(translation => translation.TranslatedText == null);
        (await CountPermitsAsync()).ShouldBe((0, 0));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Fill_WithABlankText_ShouldReturn400(string typedText)
    {
        // Arrange
        Translation row = Row(1);
        await SeedAsync(row, Row(2));

        // Act
        HttpResponseMessage response = await FillAsync(TranslatorClient(), row.Id, typedText);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ReadErrorCodeAsync(response)).ShouldBe("Translations.Validation");
    }

    [Fact]
    public async Task Fill_OnARemovedRow_ShouldReturn422()
    {
        // Arrange
        Translation row = Row(1, removed: true);
        await SeedAsync(row, Row(2));

        // Act
        HttpResponseMessage response = await FillAsync(TranslatorClient(), row.Id, Polish);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await ReadErrorCodeAsync(response)).ShouldBe("TranslationEntity.CannotEditRemoved");
    }

    [Fact]
    public async Task Fill_OnARowWithNothingToTranslate_ShouldReturn422AndLeaveNoTrace()
    {
        // Arrange
        Translation row = Row(1, source: "..");
        await SeedAsync(row, Row(2, source: ".."));

        // Act
        HttpResponseMessage response = await FillAsync(TranslatorClient(), row.Id, Polish);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.UnprocessableEntity);
        (await ReadErrorCodeAsync(response)).ShouldBe("TranslationEntity.CannotEditNothingToTranslate");
        (await ReadRowsAsync()).ShouldAllBe(translation => translation.TranslatedText == null);
        (await CountPermitsAsync()).ShouldBe((0, 0));
    }

    [Fact]
    public async Task Fill_WhenTheIdenticalRowsHaveNothingToTranslate_ShouldSaveTheRowAloneAndLeaveThemAsTheyAre()
    {
        // Arrange: only a row that already had Polish can still be saved with such an English (#1421).
        Translation row = NeedsReviewRow(1, "Stara", newSource: "..");
        await SeedAsync(row, Row(2, source: ".."), Row(3, source: ".."));

        // Act
        HttpResponseMessage response = await FillAsync(TranslatorClient(), row.Id, Polish);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        FillIdenticalTranslationsResponse body = (await response.Content.ReadFromJsonAsync<FillIdenticalTranslationsResponse>(JsonOptions))!;
        body.FilledCount.ShouldBe(0);
        body.TranslationSaved.ShouldBeTrue();
        (await ReadRowsAsync()).Select(translation => (translation.FragmentKey.GossipId, translation.Status)).ShouldBe([
            (1L, TranslationStatus.NeedsReview),
            (2L, TranslationStatus.NothingToTranslate),
            (3L, TranslationStatus.NothingToTranslate)
        ]);
        (await CountPermitsAsync()).Saves.ShouldBe(1);
    }

    [Fact]
    public async Task Fill_WithTheEmptyId_ShouldReturn400WithTheValidationCode()
    {
        // Act
        HttpResponseMessage response = await FillAsync(TranslatorClient(), TranslationId.Empty, Polish);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
        (await ReadErrorCodeAsync(response)).ShouldBe("Translations.Validation");
    }

    [Fact]
    public async Task Fill_WithUnknownId_ShouldReturn404()
    {
        // Act
        HttpResponseMessage response = await FillAsync(TranslatorClient(), TranslationId.Create(), Polish);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Fill_WithoutToken_ShouldReturn401()
    {
        // Arrange
        Translation row = Row(1);
        await SeedAsync(row, Row(2));

        // Act
        HttpResponseMessage response = await FillAsync(_factory.CreateClient(), row.Id, Polish);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
        (await ReadRowsAsync()).ShouldAllBe(translation => translation.TranslatedText == null);
    }

    [Fact]
    public async Task Fill_WithoutTheTranslatorRole_ShouldReturn403()
    {
        // Arrange
        Translation row = Row(1);
        await SeedAsync(row, Row(2));
        using HttpClient client = Client(_factory, "Reader", Guid.NewGuid());

        // Act
        HttpResponseMessage response = await FillAsync(client, row.Id, Polish);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
        (await ReadRowsAsync()).ShouldAllBe(translation => translation.TranslatedText == null);
    }

    [Fact]
    public async Task Fill_ShouldWriteOneInformationLineForTheFillAndOneOverwriteLinePerReplacedDraft()
    {
        // Arrange
        Translation row = Row(1);
        await SeedAsync(row, Row(2), Row(3, polish: "Inna włócznia"), Row(4, polish: "Cudza włócznia"));
        await using WebApplicationFactory<Program> host = CreateHost(saveLimit: 1_000);
        using HttpClient client = Client(host, AuthConstants.Roles.Translator, Guid.NewGuid());

        // Act
        HttpResponseMessage response = await FillAsync(client, row.Id, Polish);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        List<CapturingLoggerFactory.LogEntry> filled = HandlerEntries(EventIds.IdenticalRowsFilled);
        filled.Count.ShouldBe(1);
        filled[0].Level.ShouldBe(LogLevel.Information);
        filled[0].Message.ShouldContain($"({FileId}, 1)");
        filled[0].Message.ShouldContain("into 3 rows");
        filled[0].Message.ShouldContain("2 of them drafts");
        filled[0].Message.ShouldNotStartWith(TranslationSaveBudgetLogText.OverwrittenPrefix);
        filled[0].Message.ShouldNotStartWith(TranslationSaveBudgetLogText.BudgetPrefix);
        HandlerEntries(EventIds.TranslationOverwritten).Count.ShouldBe(2);
    }

    [Theory]
    [InlineData(2_000)]
    [InlineData(14_000)]
    public async Task Fill_IntoALargeGroup_ShouldFillEveryEmptyRowAndThenReplaceEveryDraft(int emptyRows)
    {
        // Arrange: 2,000 is the size of a common one-word group; 14,000 is just above the largest group on
        // prod (13,682 rows, 2026-11-27). The times are written to the output for the PR, never asserted.
        Translation row = Row(1);
        await SeedManyAsync(row, emptyRows);
        await using WebApplicationFactory<Program> host = CreateHost(saveLimit: 2 * (emptyRows + 1));
        using HttpClient budgetedClient = Client(host, AuthConstants.Roles.Translator, Guid.NewGuid());
        budgetedClient.Timeout = TimeSpan.FromMinutes(5);
        Stopwatch stopwatch = Stopwatch.StartNew();

        // Act
        HttpResponseMessage first = await FillAsync(budgetedClient, row.Id, Polish);
        TimeSpan firstTime = stopwatch.Elapsed;
        stopwatch.Restart();
        HttpResponseMessage second = await FillAsync(budgetedClient, row.Id, "Nowa włócznia");
        TimeSpan secondTime = stopwatch.Elapsed;

        // Assert
        _output.WriteLine(string.Create(
            CultureInfo.InvariantCulture,
            $"Fill of {emptyRows} empty rows: {firstTime.TotalSeconds:F2} s, then of {emptyRows} drafts: {secondTime.TotalSeconds:F2} s"));
        first.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await first.Content.ReadFromJsonAsync<FillIdenticalTranslationsResponse>(JsonOptions))!.FilledCount.ShouldBe(emptyRows);
        second.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await second.Content.ReadFromJsonAsync<FillIdenticalTranslationsResponse>(JsonOptions))!.FilledCount.ShouldBe(emptyRows);
        (await CountRowsWithTextAsync("Nowa włócznia")).ShouldBe(emptyRows + 1);
        (await CountPermitsAsync()).ShouldBe((2 * (emptyRows + 1), emptyRows + 1));
    }

    public FillIdenticalTranslationsTests(TranslationSystemApiFactory factory, ITestOutputHelper output)
    {
        _factory = factory;
        _output = output;
    }

    /// <summary>From a page that shows the row as it is now.</summary>
    private async Task<HttpResponseMessage> FillAsync(HttpClient client, TranslationId id, string translatedText)
        => await FillAsync(client, id, translatedText, await _factory.ShownTextTagAsync(id));

    private static Task<HttpResponseMessage> FillAsync(
        HttpClient client, TranslationId id, string translatedText, string? textTag)
        => client.SendWithTextTagAsync(
            HttpMethod.Post,
            $"/api/v1/translations/{id.Value}/fill-identical",
            new FillIdenticalTranslationsRequest(translatedText),
            textTag);

    private HttpClient TranslatorClient() => Client(_factory, AuthConstants.Roles.Translator, Guid.NewGuid());

    private static HttpClient Client(WebApplicationFactory<Program> host, string role, Guid subject)
    {
        HttpClient client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TranslationSystemApiFactory.CreateAccessToken(role, AuthConstants.Scopes.Api, subject));
        return client;
    }

    private static HttpClient ReviewerClient(WebApplicationFactory<Program> host, Guid subject)
    {
        HttpClient client = host.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            TranslationSystemApiFactory.CreateAccessTokenWithRoles(
                subject, AuthConstants.Roles.Translator, AuthConstants.Roles.Reviewer));
        return client;
    }

    private WebApplicationFactory<Program> CreateHost(int saveLimit, int? overwriteLimit = null, IInterceptor? interceptor = null)
    {
        string saves = saveLimit.ToString(CultureInfo.InvariantCulture);
        string overwrites = (overwriteLimit ?? saveLimit).ToString(CultureInfo.InvariantCulture);
        return _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, configBuilder) =>
            {
                configBuilder.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    { "TranslationSaveBudget:SaveLimit", saves },
                    { "TranslationSaveBudget:SaveAlertThreshold", saves },
                    { "TranslationSaveBudget:OverwriteLimit", overwrites },
                    { "TranslationSaveBudget:OverwriteAlertThreshold", overwrites }
                });
            });

            builder.ConfigureTestServices(services =>
            {
                services.AddSingleton<ILoggerFactory>(_loggerFactory);

                // AddDbContext calls add up since EF Core 9, as the factory's own SQL recorder relies on.
                if (interceptor is not null)
                {
                    services.AddDbContext<ApplicationWriteDbContext>(
                        options => options.AddInterceptors(interceptor),
                        contextLifetime: ServiceLifetime.Scoped,
                        optionsLifetime: ServiceLifetime.Singleton);
                }
            });
        });
    }

    private static async Task<string?> ReadErrorCodeAsync(HttpResponseMessage response)
    {
        await using Stream stream = await response.Content.ReadAsStreamAsync();
        using JsonDocument document = await JsonDocument.ParseAsync(stream);
        return document.RootElement.TryGetProperty("errorCode", out JsonElement code) ? code.GetString() : null;
    }

    private async Task SeedAsync(params Translation[] rows)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        dbContext.Translations.AddRange(rows);
        await dbContext.SaveChangesAsync();
        await RunSeedStepsAsync(dbContext, rows);
    }

    private async Task SeedManyAsync(Translation row, int emptyRows)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        dbContext.ChangeTracker.AutoDetectChangesEnabled = false;
        dbContext.Translations.Add(row);
        dbContext.Translations.AddRange(Enumerable.Range(2, emptyRows).Select(gossipId => Row(gossipId)));
        await dbContext.SaveChangesAsync();
        dbContext.ChangeTracker.AutoDetectChangesEnabled = true;
        await RunSeedStepsAsync(dbContext, [row]);
    }

    private Translation Row(
        long gossipId,
        string source = SourceText,
        string? polish = null,
        bool approve = false,
        bool removed = false,
        string? argsOrder = null,
        string? argsId = null)
    {
        Translation row = Translation.Create(
            FragmentKey.Create(FileId, gossipId).Value,
            TranslationSource.Create(source, argsOrder, argsId).Value,
            _versionId,
            Now).Value;

        AddSeedStep(row, async (dbContext, seeded) =>
        {
            if (polish is not null)
            {
                await dbContext.SeedProposalAsync(seeded, polish, _seederId, Now);
            }

            if (approve)
            {
                await dbContext.SeedApprovalAsync(seeded, _seederId, Now);
            }

            if (removed)
            {
                seeded.MarkRemoved(_versionId, Now);
            }
        });

        return row;
    }

    /// <summary>A row whose English changed to <paramref name="newSource"/> after it got Polish (spec 0001).</summary>
    private Translation NeedsReviewRow(long gossipId, string polish, string newSource = SourceText)
    {
        Translation row = Row(gossipId, source: "Old spear[E]", polish: polish);
        AddSeedStep(row, (_, seeded) =>
        {
            seeded.ApplySourceChange(TranslationSource.Create(newSource, null, null).Value, _versionId, Now);
            return Task.CompletedTask;
        });
        return row;
    }

    private async Task<IReadOnlyList<TranslationProposal>> ReadProposalsAsync()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        return await dbContext.TranslationProposals.AsNoTracking().ToListAsync();
    }

    private async Task AddWaitingProposalAsync(TranslationId id, string polish)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = await dbContext.Translations.SingleAsync(translation => translation.Id == id);
        await dbContext.SeedProposalAsync(row, polish, _seederId, Now.AddMinutes(30));
    }

    private async Task ApproveWaitingAsync(TranslationId id)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = await dbContext.Translations.SingleAsync(translation => translation.Id == id);
        await dbContext.SeedApprovalAsync(row, _seederId, Now.AddMinutes(30));
    }

    private List<CapturingLoggerFactory.LogEntry> HandlerEntries(int eventId)
        => _loggerFactory.Entries
            .Where(entry => entry.Category == HandlerLogCategory && entry.EventId.Id == eventId)
            .ToList();

    /// <summary>Everything a fill would change in a row.</summary>
    private static (long, string?, TranslationStatus, TranslatorId?, TranslationProposalId?, TranslationProposalId?, DateTimeOffset) StateOf(
        Translation row)
        => (row.FragmentKey.GossipId, row.TranslatedText, row.Status, row.SubmittedById, row.LiveProposalId, row.WaitingProposalId, row.UpdatedAt);

    private async Task<IReadOnlyList<Translation>> ReadRowsAsync()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        return await dbContext.Translations
            .AsNoTracking()
            .OrderBy(translation => translation.FragmentKey.GossipId)
            .ToListAsync();
    }

    private async Task<int> CountRowsWithTextAsync(string polish)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        return await dbContext.Translations.CountAsync(translation => translation.TranslatedText == polish);
    }

    private async Task<(int Saves, int Overwrites)> CountPermitsAsync()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        int saves = await dbContext.TranslationSaves.CountAsync();
        int overwrites = await dbContext.TranslationSaves.CountAsync(translationSave => translationSave.ReplacedPolish);
        return (saves, overwrites);
    }

    private static async Task<TranslatorId> TranslatorIdOfAsync(WebApplicationFactory<Program> host, Guid subject)
    {
        using IServiceScope scope = host.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translator translator = await dbContext.Translators
            .AsNoTracking()
            .SingleAsync(candidate => candidate.IdentityId == IdentityId.FromValue(subject));
        return translator.Id;
    }

    private async Task RebuildArtifactAsync()
    {
        IPrecomputedTranslationFileProjector builder = _factory.Services.GetRequiredService<IPrecomputedTranslationFileProjector>();
        await builder.RebuildAsync("pl", CancellationToken.None);
    }

    private async Task WaitForRebuildsAsync()
    {
        TranslationFileRebuildScheduler scheduler = _factory.Services.GetRequiredService<TranslationFileRebuildScheduler>();
        DateTimeOffset deadline = DateTimeOffset.UtcNow + TimeSpan.FromSeconds(15);
        while (scheduler.PendingCount > 0 && DateTimeOffset.UtcNow < deadline)
        {
            await Task.Delay(10);
        }
    }

    /// <summary>
    /// Saves one twin on its own connection right before the fill's write, as a parallel save would, so the
    /// fill meets a moved concurrency token.
    /// </summary>
    private sealed class SaveTwinBeforeTheFillWrites : SaveChangesInterceptor
    {
        private readonly int _fileId;
        private readonly long _gossipId;
        private readonly string _polish;
        private int _done;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            DbContext context = eventData.Context!;
            bool fillsTheTwin = context.ChangeTracker.Entries<Translation>()
                .Any(entry => entry.State == EntityState.Modified && entry.Entity.FragmentKey.GossipId == _gossipId);
            if (fillsTheTwin && Interlocked.Exchange(ref _done, 1) == 0)
            {
                await using NpgsqlConnection connection = new(context.Database.GetConnectionString());
                await connection.OpenAsync(cancellationToken);
                await using NpgsqlCommand command = new(
                    "UPDATE translation.\"Translations\" SET \"TranslatedText\" = @polish WHERE \"FileId\" = @fileId AND \"GossipId\" = @gossipId",
                    connection);
                command.Parameters.AddWithValue("polish", _polish);
                command.Parameters.AddWithValue("fileId", _fileId);
                command.Parameters.AddWithValue("gossipId", _gossipId);
                await command.ExecuteNonQueryAsync(cancellationToken);
            }

            return await base.SavingChangesAsync(eventData, result, cancellationToken);
        }

        public SaveTwinBeforeTheFillWrites(int fileId, long gossipId, string polish)
        {
            _fileId = fileId;
            _gossipId = gossipId;
            _polish = polish;
        }
    }

    /// <summary>
    /// Runs a change of one twin once, right before the fill's write. The change uses its own connection, as a
    /// parallel request would.
    /// </summary>
    private sealed class ChangeTwinBeforeTheFillWrites : SaveChangesInterceptor
    {
        private readonly long _gossipId;
        private readonly Func<Task> _change;
        private int _done;

        public override async ValueTask<InterceptionResult<int>> SavingChangesAsync(
            DbContextEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            bool fillsTheTwin = eventData.Context!.ChangeTracker.Entries<Translation>()
                .Any(entry => entry.State == EntityState.Modified && entry.Entity.FragmentKey.GossipId == _gossipId);
            if (fillsTheTwin && Interlocked.Exchange(ref _done, 1) == 0)
            {
                await _change();
            }

            return await base.SavingChangesAsync(eventData, result, cancellationToken);
        }

        public ChangeTwinBeforeTheFillWrites(long gossipId, Func<Task> change)
        {
            _gossipId = gossipId;
            _change = change;
        }
    }

    /// <summary>Counts the permit inserts, so a test can tell a refusal that wrote none.</summary>
    private sealed class CountPermitInserts : DbCommandInterceptor
    {
        private int _inserts;

        public int Inserts => _inserts;

        public override ValueTask<int> NonQueryExecutedAsync(
            DbCommand command,
            CommandExecutedEventData eventData,
            int result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("INSERT INTO \"translation\".\"TranslationSaves\"", StringComparison.Ordinal))
            {
                Interlocked.Increment(ref _inserts);
            }

            return base.NonQueryExecutedAsync(command, eventData, result, cancellationToken);
        }
    }

    // The fill accepts its changes only after the commit, so they are still Modified at the commit.
    private static bool WritesTranslations(DbContext context) =>
        context.ChangeTracker.Entries<Translation>().Any(entry => entry.State == EntityState.Modified);

    /// <summary>Queues a proposal step for <see cref="SeedAsync"/>, after any step the row already has.</summary>
    private void AddSeedStep(Translation row, Func<ApplicationWriteDbContext, Translation, Task> step)
    {
        if (_seedSteps.Remove(row.Id, out Func<ApplicationWriteDbContext, Translation, Task>? earlier))
        {
            _seedSteps[row.Id] = async (dbContext, seeded) =>
            {
                await earlier(dbContext, seeded);
                await step(dbContext, seeded);
            };
            return;
        }

        _seedSteps[row.Id] = step;
    }

    /// <summary>
    /// Runs each row's queued steps after the rows are saved: a new row and its first proposal point at each
    /// other, so EF cannot insert both in one save.
    /// </summary>
    private async Task RunSeedStepsAsync(ApplicationWriteDbContext dbContext, IEnumerable<Translation> rows)
    {
        foreach (Translation row in rows)
        {
            if (_seedSteps.Remove(row.Id, out Func<ApplicationWriteDbContext, Translation, Task>? steps))
            {
                await steps(dbContext, row);
                await dbContext.SaveChangesAsync();
            }
        }
    }
}

using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.SharedKernel.Authorization;
using LotroKoniecDev.SharedKernel.StronglyTypedIds;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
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
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.Translations;

/// <summary>A row's history (#50, spec 0014) against real PostgreSQL.</summary>
[Collection("TranslationApi")]
public sealed class ListTranslationHistoryTests : IAsyncLifetime
{
    private const int FileId = 620756992;
    private const string AuthorName = "Frodo Baggins";
    private const string ReviewerName = "Samwise Gamgee";
    private static readonly DateTimeOffset Now = new(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly TranslationSystemApiFactory _factory;
    private GameVersionId _versionId;
    private TranslatorId _authorId;
    private TranslatorId _reviewerId;

    public async Task InitializeAsync()
    {
        await _factory.ResetDatabaseAsync(
            "TRUNCATE translation.\"Translations\", translation.\"GameVersions\", translation.\"TranslationArtifacts\", translation.\"Translators\" CASCADE;");

        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();

        GameVersion gameVersion = GameVersion.Create(LotroNotationVersion.Create("48.0").Value, Now, []).Value;
        dbContext.GameVersions.Add(gameVersion);

        Translator author = Translator.Create(IdentityId.Create(), DisplayName.Create(AuthorName).Value, email: null, Now).Value;
        Translator reviewer = Translator.Create(IdentityId.Create(), DisplayName.Create(ReviewerName).Value, email: null, Now).Value;
        dbContext.Translators.AddRange(author, reviewer);

        await dbContext.SaveChangesAsync();
        _versionId = gameVersion.Id;
        _authorId = author.Id;
        _reviewerId = reviewer.Id;
    }

    public Task DisposeAsync()
    {
        _factory.ReadContextSqlRecorder.BeforeCommand = null;
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Get_ShouldListEveryProposalOfTheRowNewestFirstWithWhatBecameOfIt()
    {
        // Arrange: a draft that a newer save replaced, that newer text approved, and a change that waits. The
        // other row's text stays out.
        TranslationId id = await SeedRowAsync(1, async (dbContext, row) =>
        {
            await dbContext.SeedProposalAsync(row, "Szkic", _authorId, Now);
            await dbContext.SeedProposalAsync(row, "Zatwierdzony", _authorId, Now.AddHours(1));
            await dbContext.SeedApprovalAsync(row, _reviewerId, Now.AddHours(2));
            await dbContext.SeedProposalAsync(row, "Czeka", _reviewerId, Now.AddHours(3));
        });
        await SeedRowAsync(2, (dbContext, row) => dbContext.SeedProposalAsync(row, "Inny wiersz", _authorId, Now));

        // Act
        PaginationResponse<TranslationHistoryEntryResponse> history = await GetAsync(TranslatorClient(), id);

        // Assert
        history.TotalCount.ShouldBe(3);
        history.Page.ShouldBe(1);
        history.PageSize.ShouldBe(20);
        history.Items.ShouldAllBe(entry => entry.Kind == "proposal");
        history.Items.Select(entry => entry.CreatedAt).ShouldBe([Now.AddHours(3), Now.AddHours(1), Now]);
        history.Items.Select(entry => entry.Author.DisplayName).ShouldBe([ReviewerName, AuthorName, AuthorName]);

        List<TranslationHistoryProposalResponse> proposals = history.Items.Select(entry => entry.Proposal.ShouldNotBeNull()).ToList();
        proposals.Select(proposal => proposal.Text).ShouldBe(["Czeka", "Zatwierdzony", "Szkic"]);
        proposals.Select(proposal => proposal.Outcome).ShouldBe(
            [TranslationProposalOutcome.Waiting, TranslationProposalOutcome.Approved, TranslationProposalOutcome.Replaced]);
        proposals.Select(proposal => proposal.DecidedBy?.DisplayName).ShouldBe([null, ReviewerName, null]);
        proposals.Select(proposal => proposal.DecidedAt).ShouldBe([null, Now.AddHours(2), Now.AddHours(1)]);
        proposals.Select(proposal => proposal.IsLive).ShouldBe([false, true, false]);
        proposals.ShouldAllBe(proposal => proposal.Origin == TranslationProposalOrigin.Save);
        proposals.ShouldAllBe(proposal => proposal.CopiedFromProposalId == null && proposal.CopiedFromCreatedAt == null);
    }

    [Fact]
    public async Task Get_AfterARestore_ShouldNameTheVersionItPutBackItsAuthorAndWhoPutItBack()
    {
        // Arrange
        TranslationProposalId olderId = TranslationProposalId.Empty;
        TranslationId id = await SeedRowAsync(1, async (dbContext, row) =>
        {
            TranslationProposal older = await SeedAnOlderApprovedTextAsync(dbContext, row);
            olderId = older.Id;
            await dbContext.SeedRestoreAsync(row, older, _reviewerId, Now.AddHours(5));
        });

        // Act
        PaginationResponse<TranslationHistoryEntryResponse> history = await GetAsync(TranslatorClient(), id);

        // Assert
        history.TotalCount.ShouldBe(3);
        TranslationHistoryEntryResponse restore = history.Items.First();
        restore.CreatedAt.ShouldBe(Now.AddHours(5));
        restore.Author.DisplayName.ShouldBe(AuthorName);
        TranslationHistoryProposalResponse proposal = restore.Proposal.ShouldNotBeNull();
        proposal.Text.ShouldBe("Stary");
        proposal.Origin.ShouldBe(TranslationProposalOrigin.OlderVersionPutBack);
        proposal.CopiedFromProposalId.ShouldBe(olderId);
        proposal.CopiedFromCreatedAt.ShouldBe(Now);
        proposal.DecidedBy.ShouldNotBeNull().DisplayName.ShouldBe(ReviewerName);
        proposal.DecidedAt.ShouldBe(Now.AddHours(5));
        proposal.IsLive.ShouldBeTrue();
        history.Items.Skip(1).ShouldAllBe(entry => !entry.Proposal!.IsLive);
    }

    [Fact]
    public async Task Get_AfterAnApprovalAgain_ShouldNameTheTimeOfTheTextItCopies()
    {
        // Arrange
        TranslationId id = await SeedRowAsync(1, async (dbContext, row) =>
        {
            await dbContext.SeedApprovedTextAsync(row, "Polski", _authorId, _reviewerId, Now);
            ChangeTheEnglish(row, "English reworded", Now.AddHours(1));
            await dbContext.SeedApprovalAgainAsync(row, _reviewerId, Now.AddHours(2));
        });

        // Act
        PaginationResponse<TranslationHistoryEntryResponse> history = await GetAsync(TranslatorClient(), id);

        // Assert
        TranslationHistoryProposalResponse proposal = history.Items.First().Proposal.ShouldNotBeNull();
        proposal.Origin.ShouldBe(TranslationProposalOrigin.ApprovedAgain);
        proposal.CopiedFromCreatedAt.ShouldBe(Now);
    }

    [Fact]
    public async Task Get_AfterARestoreOfABackfilledText_ShouldGiveNoTimeForTheVersionItPutBack()
    {
        // Arrange: a backfilled text's own time is only approximate (spec 0014 "Backfill").
        TranslationProposalId olderId = TranslationProposalId.Empty;
        TranslationId id = await SeedRowAsync(1, async (dbContext, row) =>
        {
            TranslationProposal older = await SeedAnOlderApprovedTextAsync(dbContext, row);
            olderId = older.Id;
            await dbContext.SeedRestoreAsync(row, older, _reviewerId, Now.AddHours(5));
        });
        await _factory.ExecuteSqlAsync(
            $"UPDATE translation.\"TranslationProposals\" SET \"Origin\" = 'Backfill' WHERE \"Id\" = '{olderId.Value}';");

        // Act
        PaginationResponse<TranslationHistoryEntryResponse> history = await GetAsync(TranslatorClient(), id);

        // Assert
        history.Items.First().Proposal.ShouldNotBeNull().CopiedFromCreatedAt.ShouldBeNull();
        history.Items.First().Proposal!.CopiedFromProposalId.ShouldBe(olderId);
        history.Items.Last().Proposal.ShouldNotBeNull().Origin.ShouldBe(TranslationProposalOrigin.Backfill);
    }

    [Fact]
    public async Task Get_AfterAnApprovalAgainOfABackfilledText_ShouldGiveNoTimeForTheTextItCopies()
    {
        // Arrange: a backfilled text's own time is only approximate (spec 0014 "Backfill").
        TranslationProposalId copiedId = TranslationProposalId.Empty;
        TranslationId id = await SeedRowAsync(1, async (dbContext, row) =>
        {
            copiedId = (await dbContext.SeedApprovedTextAsync(row, "Polski", _authorId, _reviewerId, Now)).Id;
            ChangeTheEnglish(row, "English reworded", Now.AddHours(1));
            await dbContext.SeedApprovalAgainAsync(row, _reviewerId, Now.AddHours(2));
        });
        await _factory.ExecuteSqlAsync(
            $"UPDATE translation.\"TranslationProposals\" SET \"Origin\" = 'Backfill' WHERE \"Id\" = '{copiedId.Value}';");

        // Act
        PaginationResponse<TranslationHistoryEntryResponse> history = await GetAsync(TranslatorClient(), id);

        // Assert
        TranslationHistoryProposalResponse proposal = history.Items.First().Proposal.ShouldNotBeNull();
        proposal.Origin.ShouldBe(TranslationProposalOrigin.ApprovedAgain);
        proposal.CopiedFromProposalId.ShouldBe(copiedId);
        proposal.CopiedFromCreatedAt.ShouldBeNull();
    }

    [Fact]
    public async Task Get_ACopyOfAnIdenticalText_ShouldGiveNoTimeForTheTextOfTheOtherRow()
    {
        // Arrange: the copied proposal is not in this history, so its time would point at nothing here.
        TranslationProposalId copiedId = TranslationProposalId.Empty;
        await SeedRowAsync(1, async (dbContext, row) =>
            copiedId = (await dbContext.SeedProposalAsync(row, "Włócznia", _authorId, Now)).Id);
        TranslationId twinId = await SeedRowAsync(2, async (dbContext, row) =>
        {
            await dbContext.SaveRowFirstAsync(row);
            _ = row.Propose("Włócznia", _authorId, TranslationProposalOrigin.IdenticalTextCopy, copiedId, Now.AddHours(1)).Value;
            await dbContext.SaveChangesAsync();
        });

        // Act
        PaginationResponse<TranslationHistoryEntryResponse> history = await GetAsync(TranslatorClient(), twinId);

        // Assert
        TranslationHistoryProposalResponse copy = history.Items.ShouldHaveSingleItem().Proposal.ShouldNotBeNull();
        copy.CopiedFromProposalId.ShouldBe(copiedId);
        copy.CopiedFromCreatedAt.ShouldBeNull();
    }

    [Fact]
    public async Task Get_WhenAnApprovalLandsWhileTheHistoryIsRead_ShouldMarkOnlyTheTextThatIsInTheGameNow()
    {
        // Arrange: another admin approves the waiting text after this request read the row and right before it
        // reads the entries.
        TranslationId id = await SeedRowAsync(1, async (dbContext, row) =>
        {
            await dbContext.SeedApprovedTextAsync(row, "Był w grze", _authorId, _reviewerId, Now);
            await dbContext.SeedProposalAsync(row, "Czekał", _authorId, Now.AddHours(1));
        });
        bool approved = false;
        _factory.ReadContextSqlRecorder.BeforeCommand = command =>
        {
            if (!approved && command.Contains("\"TranslationProposals\"") && command.Contains("ORDER BY"))
            {
                approved = true;
                ApproveTheWaitingTextAsync(id).GetAwaiter().GetResult();
            }
        };

        // Act
        PaginationResponse<TranslationHistoryEntryResponse> history = await GetAsync(AdminClient(), id);

        // Assert
        approved.ShouldBeTrue();
        history.Items.Where(entry => entry.Proposal!.IsLive).Select(entry => entry.Proposal!.Text).ShouldBe(["Czekał"]);
        ApprovableTextsOf(history).ShouldBe(["Był w grze"]);
    }

    [Fact]
    public async Task Get_ATextOfAnErasedAccount_ShouldNameTheErasedAccount()
    {
        // Arrange (ADR-0065)
        TranslationId id = await SeedRowAsync(
            1, (dbContext, row) => dbContext.SeedApprovedTextAsync(row, "Polski", _authorId, _reviewerId, Now));
        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
            (await dbContext.Translators.SingleAsync(translator => translator.Id == _authorId)).Erase();
            await dbContext.SaveChangesAsync();
        }

        // Act
        PaginationResponse<TranslationHistoryEntryResponse> history = await GetAsync(TranslatorClient(), id);

        // Assert
        history.Items.ShouldHaveSingleItem().Author.DisplayName.ShouldBe("Usunięte konto");
    }

    [Fact]
    public async Task Get_PageByPage_ShouldReachEveryEntryOnceNewestFirst()
    {
        // Arrange
        TranslationId id = await SeedRowWithSavesAsync(count: 5);

        // Act
        PaginationResponse<TranslationHistoryEntryResponse> first = await GetAsync(TranslatorClient(), id, "?page=1&pageSize=2");
        PaginationResponse<TranslationHistoryEntryResponse> second = await GetAsync(TranslatorClient(), id, "?page=2&pageSize=2");
        PaginationResponse<TranslationHistoryEntryResponse> last = await GetAsync(TranslatorClient(), id, "?page=3&pageSize=2");

        // Assert
        TextsOf(first).ShouldBe(["Tekst 5", "Tekst 4"]);
        TextsOf(second).ShouldBe(["Tekst 3", "Tekst 2"]);
        TextsOf(last).ShouldBe(["Tekst 1"]);
        second.TotalCount.ShouldBe(5);
        second.TotalPages.ShouldBe(3);
    }

    [Fact]
    public async Task Get_OnAMiddlePage_ShouldLinkTheOtherPagesOfThisRowsHistory()
    {
        // Arrange
        TranslationId id = await SeedRowWithSavesAsync(count: 5);

        // Act
        PaginationResponse<TranslationHistoryEntryResponse> middle = await GetAsync(TranslatorClient(), id, "?page=2&pageSize=2");

        // Assert: the row's id is in the path of every page link, never lost to the query.
        string path = $"/api/v1/translations/{id.Value}/history";
        PathAndQueryOf(middle, Rels.Self).ShouldBe($"{path}?page=2&pageSize=2");
        PathAndQueryOf(middle, Rels.FirstPage).ShouldBe($"{path}?page=1&pageSize=2");
        PathAndQueryOf(middle, Rels.PreviousPage).ShouldBe($"{path}?page=1&pageSize=2");
        PathAndQueryOf(middle, Rels.NextPage).ShouldBe($"{path}?page=3&pageSize=2");
        PathAndQueryOf(middle, Rels.LastPage).ShouldBe($"{path}?page=3&pageSize=2");
    }

    [Theory]
    [InlineData("?page=0&pageSize=0", 1, 1)]
    [InlineData("?page=-5&pageSize=-5", 1, 1)]
    [InlineData("?pageSize=1000", 1, 100)]
    public async Task Get_WithAPageOutsideTheLimits_ShouldUseTheNearestLimit(string query, int page, int pageSize)
    {
        // Arrange
        TranslationId id = await SeedRowWithSavesAsync(count: 1);

        // Act
        PaginationResponse<TranslationHistoryEntryResponse> history = await GetAsync(TranslatorClient(), id, query);

        // Assert
        history.Page.ShouldBe(page);
        history.PageSize.ShouldBe(pageSize);
        history.Items.ShouldHaveSingleItem();
    }

    [Theory]
    [InlineData("?page=2")]
    [InlineData("?page=2147483647")]
    [InlineData("?page=2147483647&pageSize=100")]
    public async Task Get_PastTheLastPage_ShouldReturnNoEntriesTheTrueTotalAndAWayBack(string query)
    {
        // Arrange
        TranslationId id = await SeedRowWithSavesAsync(count: 1);

        // Act
        PaginationResponse<TranslationHistoryEntryResponse> history = await GetAsync(TranslatorClient(), id, query);

        // Assert
        history.Items.ShouldBeEmpty();
        history.TotalCount.ShouldBe(1);
        history.Links.ShouldContain(link => link.Rel == Rels.FirstPage);
    }

    [Fact]
    public async Task Get_ARowNobodyTranslated_ShouldReturnAnEmptyHistory()
    {
        // Arrange
        TranslationId id = await SeedRowAsync(1, (dbContext, row) => dbContext.SaveRowFirstAsync(row));

        // Act
        PaginationResponse<TranslationHistoryEntryResponse> history = await GetAsync(TranslatorClient(), id);

        // Assert
        history.Items.ShouldBeEmpty();
        history.TotalCount.ShouldBe(0);
    }

    [Fact]
    public async Task Get_ARowWithNothingToTranslate_ShouldReturnAnEmptyHistory()
    {
        // Arrange: every row has a history, also one that takes no Polish (#1422 writes there).
        TranslationId id = await SeedRowAsync(1, (dbContext, row) => dbContext.SaveRowFirstAsync(row), english: "DNT - Blah!");

        // Act
        PaginationResponse<TranslationHistoryEntryResponse> history = await GetAsync(TranslatorClient(), id);

        // Assert
        history.Items.ShouldBeEmpty();
        history.TotalCount.ShouldBe(0);
    }

    [Theory]
    [InlineData("11111111-1111-1111-1111-111111111111")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    public async Task Get_AnUnknownRow_ShouldReturn404(string id)
    {
        // Act
        HttpResponseMessage response = await TranslatorClient().GetAsync($"/api/v1/translations/{id}/history");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Get_WithoutToken_ShouldReturn401()
    {
        // Arrange: the history names people, so a visitor never reads it.
        TranslationId id = await SeedRowWithSavesAsync(count: 1);

        // Act
        HttpResponseMessage response = await _factory.CreateClient().GetAsync(HistoryRoute(id));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Get_WithoutTheTranslatorRole_ShouldReturn403()
    {
        // Arrange
        TranslationId id = await SeedRowWithSavesAsync(count: 1);

        // Act
        HttpResponseMessage response = await ClientWithRoles("Reader").GetAsync(HistoryRoute(id));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task Get_AsAdmin_ShouldLinkApproveOnTheWaitingTextAndOnOlderApprovedTextsOnly()
    {
        // Arrange: from the newest: waiting, live, older approved, replaced.
        TranslationId id = await SeedRowAsync(1, async (dbContext, row) =>
        {
            await dbContext.SeedProposalAsync(row, "Szkic", _authorId, Now.AddHours(-1));
            await SeedAnOlderApprovedTextAsync(dbContext, row);
            await dbContext.SeedProposalAsync(row, "Czeka", _authorId, Now.AddHours(4));
        });

        // Act
        PaginationResponse<TranslationHistoryEntryResponse> history = await GetAsync(AdminClient(), id);

        // Assert
        TextsOf(history).ShouldBe(["Czeka", "Nowy", "Stary", "Szkic"]);
        ApprovableTextsOf(history).ShouldBe(["Czeka", "Stary"]);
        LinkDto approve = history.Items.Single(entry => entry.Proposal!.Text == "Stary").Proposal!.Links.ShouldHaveSingleItem();
        approve.Method.ShouldBe("POST");
        new Uri(approve.Href).AbsolutePath.ShouldBe($"/api/v1/translations/{id.Value}/approve");
    }

    [Fact]
    public async Task Get_AsAdmin_ARowInNeedsReview_ShouldLinkApproveOnTheLiveTextToo()
    {
        // Arrange: the live text can be approved again, and an older one put back (spec 0014).
        TranslationId id = await SeedRowAsync(1, async (dbContext, row) =>
        {
            await SeedAnOlderApprovedTextAsync(dbContext, row);
            ChangeTheEnglish(row, "English reworded", Now.AddHours(4));
            await dbContext.SaveChangesAsync();
        });

        // Act
        PaginationResponse<TranslationHistoryEntryResponse> history = await GetAsync(AdminClient(), id);

        // Assert
        ApprovableTextsOf(history).ShouldBe(["Nowy", "Stary"]);
    }

    [Fact]
    public async Task Get_AsAdmin_ARemovedRow_ShouldListTheHistoryWithoutAnApproveLink()
    {
        // Arrange
        TranslationId id = await SeedRowAsync(1, async (dbContext, row) =>
        {
            await SeedAnOlderApprovedTextAsync(dbContext, row);
            row.MarkRemoved(_versionId, Now.AddHours(4));
            await dbContext.SaveChangesAsync();
        });

        // Act
        PaginationResponse<TranslationHistoryEntryResponse> history = await GetAsync(AdminClient(), id);

        // Assert
        TextsOf(history).ShouldBe(["Nowy", "Stary"]);
        ApprovableTextsOf(history).ShouldBeEmpty();
    }

    [Theory]
    [InlineData(AuthConstants.Roles.Translator)]
    [InlineData(AuthConstants.Roles.Translator, AuthConstants.Roles.Reviewer)]
    public async Task Get_WithoutTheAdminRole_ShouldListTheHistoryWithoutAnApproveLink(params string[] roles)
    {
        // Arrange: only the admin approves until #1368.
        TranslationId id = await SeedRowAsync(1, SeedAnOlderApprovedTextAsync);

        // Act
        PaginationResponse<TranslationHistoryEntryResponse> history = await GetAsync(ClientWithRoles(roles), id);

        // Assert
        TextsOf(history).ShouldBe(["Nowy", "Stary"]);
        ApprovableTextsOf(history).ShouldBeEmpty();
    }

    public ListTranslationHistoryTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    private static string HistoryRoute(TranslationId id) => $"/api/v1/translations/{id.Value}/history";

    private static List<string> TextsOf(PaginationResponse<TranslationHistoryEntryResponse> history) =>
        history.Items.Select(entry => entry.Proposal!.Text).ToList();

    private static List<string> ApprovableTextsOf(PaginationResponse<TranslationHistoryEntryResponse> history) =>
        history.Items
            .Select(entry => entry.Proposal!)
            .Where(proposal => proposal.Links.Any(link => link.Rel == Rels.Approve))
            .Select(proposal => proposal.Text)
            .ToList();

    private static string PathAndQueryOf(PaginationResponse<TranslationHistoryEntryResponse> history, string rel) =>
        new Uri(history.Links.Single(link => link.Rel == rel).Href).PathAndQuery;

    private void ChangeTheEnglish(Translation row, string english, DateTimeOffset at) =>
        row.ApplySourceChange(TranslationSource.Create(english, null, null).Value, _versionId, at);

    /// <summary>The approved text "Stary", and then "Nowy" approved over it. Returns the older one.</summary>
    private async Task<TranslationProposal> SeedAnOlderApprovedTextAsync(ApplicationWriteDbContext dbContext, Translation row)
    {
        await dbContext.SeedProposalAsync(row, "Stary", _authorId, Now);
        TranslationProposal older = await dbContext.SeedApprovalAsync(row, _reviewerId, Now.AddHours(1));
        await dbContext.SeedApprovedTextAsync(row, "Nowy", _reviewerId, _reviewerId, Now.AddHours(2));
        return older;
    }

    /// <summary>Another admin's approve of the waiting proposal.</summary>
    private async Task ApproveTheWaitingTextAsync(TranslationId id)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = await dbContext.Translations.SingleAsync(translation => translation.Id == id);
        await dbContext.SeedApprovalAsync(row, _reviewerId, Now.AddHours(2));
    }

    private Task<TranslationId> SeedRowWithSavesAsync(int count) =>
        SeedRowAsync(1, async (dbContext, row) =>
        {
            for (int number = 1; number <= count; number++)
            {
                await dbContext.SeedProposalAsync(row, $"Tekst {number}", _authorId, Now.AddMinutes(number));
            }
        });

    private async Task<TranslationId> SeedRowAsync(
        int gossipId,
        Func<ApplicationWriteDbContext, Translation, Task> seedProposals,
        string english = "English")
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = Translation.Create(
            FragmentKey.Create(FileId, gossipId).Value,
            TranslationSource.Create(english, null, null).Value,
            _versionId,
            Now.AddDays(-1)).Value;
        await seedProposals(dbContext, row);
        return row.Id;
    }

    private static async Task<PaginationResponse<TranslationHistoryEntryResponse>> GetAsync(
        HttpClient client,
        TranslationId id,
        string query = "")
    {
        using HttpRequestMessage request = new(HttpMethod.Get, HistoryRoute(id) + query);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(MediaTypes.HateoasJson));
        HttpResponseMessage response = await client.SendAsync(request);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<PaginationResponse<TranslationHistoryEntryResponse>>(JsonOptions))!;
    }

    private HttpClient AdminClient() => ClientWithRoles(AuthConstants.Roles.Admin);

    private HttpClient TranslatorClient() => ClientWithRoles(AuthConstants.Roles.Translator);

    private HttpClient ClientWithRoles(params string[] roles)
    {
        HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TranslationSystemApiFactory.CreateAccessTokenWithRoles(Guid.NewGuid(), roles));
        return client;
    }
}

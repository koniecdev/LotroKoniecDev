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

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.Hateoas;

/// <summary>
/// Pins that a translation's links follow the caller's role and the row's state, so no action that
/// leads nowhere is offered, that pagination links keep the active filters, and that plain
/// <c>application/json</c> carries no links.
/// </summary>
[Collection("TranslationApi")]
public sealed class TranslationAggregateHateoasTests : IAsyncLifetime
{
    private const int FileId = 620756992;
    private static readonly DateTimeOffset Now = new(2026, 6, 13, 0, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly TranslationSystemApiFactory _factory;
    private readonly Dictionary<TranslationId, Func<ApplicationWriteDbContext, Translation, Task>> _seedSteps = [];
    private GameVersionId _versionId;
    private TranslatorId _seederId;
    private Guid _seederSubject;

    public TranslationAggregateHateoasTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    public async Task InitializeAsync()
    {
        await _factory.ResetDatabaseAsync(
            "TRUNCATE translation.\"Translations\", translation.\"GameVersions\", translation.\"Translators\" CASCADE;");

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
        _seederSubject = seeder.IdentityId.Value;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Theory]
    [InlineData(TranslationStatus.Draft)]
    [InlineData(TranslationStatus.NeedsReview)]
    public async Task GetTranslation_AsAdmin_WithAWaitingProposal_ReturnsSelfUpsertAndBothDecisionsOnTheProposal(TranslationStatus status)
    {
        // Arrange
        Translation row = await SeedAsync(Row(1, "Aragorn", status));

        // Act
        TranslationDetailResponse response = await GetHateoasAsync<TranslationDetailResponse>(
            AdminClient(), $"/api/v1/translations/{row.Id.Value}");

        // Assert: a decision names a proposal, so it sits on the proposal the reviewer sees (spec 0014, ADR-0040).
        response.Links.Count.ShouldBe(4);
        response.Links.ShouldContain(l => l.Rel == Rels.Self && l.Method == "GET");
        response.Links.ShouldContain(l => l.Rel == Rels.History && l.Method == "GET");
        response.Links.ShouldContain(l => l.Rel == Rels.Upsert && l.Method == "PUT");
        response.Links.ShouldContain(l => l.Rel == Rels.SameSourceText && l.Method == "GET");
        response.Links.ShouldNotContain(l => l.Rel == Rels.Approve);

        LinkDto selfLink = response.Links.First(l => l.Rel == Rels.Self);
        selfLink.Href.ShouldContain($"/api/v1/translations/{row.Id.Value}");
        Uri.TryCreate(selfLink.Href, UriKind.Absolute, out _).ShouldBeTrue();

        TranslationProposalResponse waiting = response.WaitingProposal.ShouldNotBeNull();
        waiting.Links.Select(l => l.Rel).ShouldBe([Rels.Approve, Rels.Reject]);
        LinkDto approveLink = waiting.Links.First();
        approveLink.Method.ShouldBe("POST");
        approveLink.Href.ShouldContain($"/api/v1/translations/{row.Id.Value}/approve");

        LinkDto sameSourceTextLink = response.Links.First(l => l.Rel == Rels.SameSourceText);
        sameSourceTextLink.Href.ShouldContain($"/api/v1/translations/{row.Id.Value}/same-source-text");

        LinkDto historyLink = response.Links.First(l => l.Rel == Rels.History);
        historyLink.Href.ShouldContain($"/api/v1/translations/{row.Id.Value}/history");
    }

    [Fact]
    public async Task GetTranslation_AsTranslator_DraftRow_ReturnsSelfAndUpsert_ButNotApprove()
    {
        // Arrange
        Translation row = await SeedAsync(Row(1, "Aragorn", TranslationStatus.Draft));

        // Act
        TranslationDetailResponse response = await GetHateoasAsync<TranslationDetailResponse>(
            TranslatorClient(), $"/api/v1/translations/{row.Id.Value}");

        // Assert: every translator may open the same-text panel (#1347).
        response.Links.Count.ShouldBe(4);
        response.Links.ShouldContain(l => l.Rel == Rels.Self && l.Method == "GET");
        response.Links.ShouldContain(l => l.Rel == Rels.History && l.Method == "GET");
        response.Links.ShouldContain(l => l.Rel == Rels.Upsert && l.Method == "PUT");
        response.Links.ShouldContain(l => l.Rel == Rels.SameSourceText && l.Method == "GET");
        response.Links.ShouldNotContain(l => l.Rel == Rels.Approve);
        response.WaitingProposal.ShouldNotBeNull().Links.ShouldBeEmpty();
    }

    [Fact]
    public async Task GetTranslation_AsTranslator_UpsertPointsAtTheRowsOwnTextAddress()
    {
        // Arrange: the address of the save names the row (#1588).
        Translation row = await SeedAsync(Row(1, "Aragorn", TranslationStatus.Draft));

        // Act
        TranslationDetailResponse response = await GetHateoasAsync<TranslationDetailResponse>(
            TranslatorClient(), $"/api/v1/translations/{row.Id.Value}");

        // Assert
        LinkDto upsertLink = response.Links.Single(l => l.Rel == Rels.Upsert);
        upsertLink.Method.ShouldBe("PUT");
        new Uri(upsertLink.Href).AbsolutePath.ShouldBe($"/api/v1/translations/{row.Id.Value}/translated-text");
    }

    [Fact]
    public async Task ListTranslations_AsTranslator_EachItemsUpsertPointsAtThatRowsOwnTextAddress()
    {
        // Arrange
        Translation first = await SeedAsync(Row(1, "Aragorn", TranslationStatus.Draft));
        Translation second = await SeedAsync(Row(2, "Boromir", TranslationStatus.Untranslated));

        // Act
        PaginationResponse<TranslationListItemResponse> response =
            await GetHateoasAsync<PaginationResponse<TranslationListItemResponse>>(
                TranslatorClient(), "/api/v1/translations?page=1&pageSize=50");

        // Assert
        new Uri(response.Items.Single(i => i.Id == first.Id).Links.Single(l => l.Rel == Rels.Upsert).Href).AbsolutePath
            .ShouldBe($"/api/v1/translations/{first.Id.Value}/translated-text");
        new Uri(response.Items.Single(i => i.Id == second.Id).Links.Single(l => l.Rel == Rels.Upsert).Href).AbsolutePath
            .ShouldBe($"/api/v1/translations/{second.Id.Value}/translated-text");
    }

    [Theory]
    [InlineData(TranslationStatus.Untranslated)]
    [InlineData(TranslationStatus.Approved)]
    public async Task GetTranslation_AsAdmin_WithoutPendingPolish_DoesNotAdvertiseApprove(TranslationStatus status)
    {
        // Arrange
        Translation row = await SeedAsync(Row(1, "Aragorn", status));

        // Act
        TranslationDetailResponse response = await GetHateoasAsync<TranslationDetailResponse>(
            AdminClient(), $"/api/v1/translations/{row.Id.Value}");

        // Assert: the live text of an approved row is not approved again (spec 0014).
        response.Links.ShouldContain(l => l.Rel == Rels.Self);
        response.Links.ShouldContain(l => l.Rel == Rels.Upsert);
        response.Links.ShouldNotContain(l => l.Rel == Rels.Approve);
        (response.LiveProposal?.Links ?? []).ShouldNotContain(l => l.Rel == Rels.Approve);
        response.WaitingProposal.ShouldBeNull();
    }

    [Fact]
    public async Task GetTranslation_AsAdmin_TheLiveTextOfANeedsReviewRow_AdvertisesApproveAgain()
    {
        // Arrange: the old Polish may still fit the new English, so it can be approved again (spec 0014).
        Translation row = await SeedAsync(Row(1, "Aragorn", TranslationStatus.Approved));
        await ChangeTheEnglishAsync(row.Id);

        // Act
        TranslationDetailResponse response = await GetHateoasAsync<TranslationDetailResponse>(
            AdminClient(), $"/api/v1/translations/{row.Id.Value}");

        // Assert
        response.Status.ShouldBe(TranslationStatus.NeedsReview);
        response.LiveProposal.ShouldNotBeNull().Links.ShouldContain(l => l.Rel == Rels.Approve && l.Method == "POST");
    }

    [Fact]
    public async Task GetTranslation_AsAdmin_ATextWithAnotherMarkerCountThanTheEnglish_StillAdvertisesApprove()
    {
        // Arrange: the approve refuses it, and the refusal tells the reviewer why (#1524).
        Translation row = await SeedAsync(Row(1, "Aragorn", TranslationStatus.Approved));
        await ChangeTheEnglishAsync(row.Id, "Aragorn, <--DO_NOT_TOUCH!-->");

        // Act
        TranslationDetailResponse response = await GetHateoasAsync<TranslationDetailResponse>(
            AdminClient(), $"/api/v1/translations/{row.Id.Value}");

        // Assert
        response.LiveProposal.ShouldNotBeNull().Links.ShouldContain(l => l.Rel == Rels.Approve && l.Method == "POST");
    }

    [Fact]
    public async Task ListTranslations_AsAdmin_ATextWithAnotherMarkerCountThanTheEnglish_StillAdvertisesApprove()
    {
        // Arrange: only a row with this link can be ticked, and bulk approve skips and counts such a row (#1524).
        Translation row = await SeedAsync(Row(1, "Aragorn", TranslationStatus.Approved));
        await ChangeTheEnglishAsync(row.Id, "Aragorn, <--DO_NOT_TOUCH!-->");

        // Act
        PaginationResponse<TranslationListItemResponse> response =
            await GetHateoasAsync<PaginationResponse<TranslationListItemResponse>>(
                AdminClient(), "/api/v1/translations?page=1&pageSize=50");

        // Assert
        response.Items.Single(i => i.Id == row.Id).ProposalToApprove.ShouldNotBeNull()
            .Links.ShouldContain(l => l.Rel == Rels.Approve && l.Method == "POST");
    }

    [Fact]
    public async Task GetTranslation_AsAdmin_ARowWhoseStampDiffersFromItsLastChange_ShowsItsProposalAndActions()
    {
        // Arrange
        Translation row = await SeedAsync(Row(1, "Aragorn", TranslationStatus.Draft));
        await _factory.SetProposalStampAsync(row.Id.Value, Now.AddHours(-5));

        // Act
        TranslationDetailResponse response = await GetHateoasAsync<TranslationDetailResponse>(
            AdminClient(), $"/api/v1/translations/{row.Id.Value}");

        // Assert
        response.WaitingProposal.ShouldNotBeNull().Links.ShouldContain(l => l.Rel == Rels.Approve && l.Method == "POST");
        response.Links.ShouldContain(l => l.Rel == Rels.Self);
        response.Links.ShouldContain(l => l.Rel == Rels.Upsert);
    }

    [Fact]
    public async Task ListTranslations_AsAdmin_ARowWhoseStampDiffersFromItsLastChange_CarriesItsProposalAndActions()
    {
        // Arrange
        Translation row = await SeedAsync(Row(1, "Aragorn", TranslationStatus.Draft));
        await _factory.SetProposalStampAsync(row.Id.Value, Now.AddHours(-5));

        // Act
        PaginationResponse<TranslationListItemResponse> response =
            await GetHateoasAsync<PaginationResponse<TranslationListItemResponse>>(
                AdminClient(), "/api/v1/translations?page=1&pageSize=50");

        // Assert
        TranslationListItemResponse item = response.Items.Single(i => i.Id == row.Id);
        item.Links.ShouldContain(l => l.Rel == Rels.Upsert && l.Method == "PUT");
        item.ProposalToApprove.ShouldNotBeNull().Links.ShouldContain(l => l.Rel == Rels.Approve && l.Method == "POST");
    }

    [Fact]
    public async Task GetTranslation_AsAdmin_RemovedRow_ReturnsOnlySelfAndHistory()
    {
        // Arrange
        Translation row = await SeedAsync(Row(1, "Aragorn", TranslationStatus.Draft, removed: true));

        // Act
        TranslationDetailResponse response = await GetHateoasAsync<TranslationDetailResponse>(
            AdminClient(), $"/api/v1/translations/{row.Id.Value}");

        // Assert: a removed row keeps its history (spec 0014).
        response.Links.Count.ShouldBe(2);
        response.Links.ShouldContain(l => l.Rel == Rels.Self && l.Method == "GET");
        response.Links.ShouldContain(l => l.Rel == Rels.History && l.Method == "GET");
        response.Links.ShouldNotContain(l => l.Rel == Rels.Upsert);
        response.Links.ShouldNotContain(l => l.Rel == Rels.SameSourceText);
        response.WaitingProposal.ShouldNotBeNull().Links.ShouldBeEmpty();
    }

    [Fact]
    public async Task GetTranslation_AsAdmin_RowWithNothingToTranslate_ReturnsOnlySelfAndHistory()
    {
        // Arrange: no save and no panel of identical rows (#1421).
        Translation row = await SeedAsync(Row(1, "DNT - Blah!"));

        // Act
        TranslationDetailResponse response = await GetHateoasAsync<TranslationDetailResponse>(
            AdminClient(), $"/api/v1/translations/{row.Id.Value}");

        // Assert
        response.Status.ShouldBe(TranslationStatus.NothingToTranslate);
        response.Links.Select(l => l.Rel).ShouldBe([Rels.Self, Rels.History]);
    }

    [Fact]
    public async Task ListTranslations_AsAdmin_ItemWithNothingToTranslate_CarriesOnlySelfAndHistory()
    {
        // Arrange
        Translation row = await SeedAsync(Row(1, "DNT - Blah!"));

        // Act
        PaginationResponse<TranslationListItemResponse> response =
            await GetHateoasAsync<PaginationResponse<TranslationListItemResponse>>(
                AdminClient(), "/api/v1/translations?status=NothingToTranslate");

        // Assert
        TranslationListItemResponse item = response.Items.ShouldHaveSingleItem();
        item.Id.ShouldBe(row.Id);
        item.Links.Select(l => l.Rel).ShouldBe([Rels.Self, Rels.History]);
    }

    [Fact]
    public async Task GetTranslation_PlainJson_OmitsLinks()
    {
        // Arrange
        Translation row = await SeedAsync(Row(1, "Aragorn", TranslationStatus.Draft));
        using HttpRequestMessage request = new(HttpMethod.Get, $"/api/v1/translations/{row.Id.Value}");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(MediaTypes.Json));

        // Act
        HttpResponseMessage httpResponse = await AdminClient().SendAsync(request);
        TranslationDetailResponse response =
            (await httpResponse.Content.ReadFromJsonAsync<TranslationDetailResponse>(JsonOptions))!;

        // Assert
        httpResponse.Content.Headers.ContentType.ShouldNotBeNull().MediaType.ShouldBe(MediaTypes.Json);
        response.Links.Count.ShouldBe(0, "plain JSON responses must not carry hypermedia links");
    }

    [Fact]
    public async Task ListTranslations_AsAdmin_ReturnsPerItemAndPaginationLinks()
    {
        // Arrange
        Translation row = await SeedAsync(Row(1, "Aragorn", TranslationStatus.Draft));

        // Act
        PaginationResponse<TranslationListItemResponse> response =
            await GetHateoasAsync<PaginationResponse<TranslationListItemResponse>>(
                AdminClient(), "/api/v1/translations?page=1&pageSize=50");

        // Assert: per-item links (self, history, upsert, same-source-text), and approve on the proposal a bulk approve sends
        TranslationListItemResponse item = response.Items.First(i => i.Id == row.Id);
        item.Links.Count.ShouldBe(4);
        item.Links.ShouldContain(l => l.Rel == Rels.Self && l.Method == "GET");
        item.Links.ShouldContain(l => l.Rel == Rels.History && l.Method == "GET");
        item.Links.ShouldContain(l => l.Rel == Rels.Upsert && l.Method == "PUT");
        item.Links.ShouldContain(l => l.Rel == Rels.SameSourceText && l.Method == "GET");
        item.ProposalToApprove.ShouldNotBeNull().Links.ShouldContain(l => l.Rel == Rels.Approve && l.Method == "POST");

        // Assert: one page, so no boundary rel (#545).
        response.Links.ShouldContain(l => l.Rel == Rels.Self && l.Method == "GET");
        response.Links.ShouldNotContain(l => l.Rel == Rels.FirstPage);
        response.Links.ShouldNotContain(l => l.Rel == Rels.LastPage);

        // Assert: these links show the frontend's checkbox toolbar (#322) and its send-back page (#1345).
        response.Links.ShouldContain(l => l.Rel == Rels.BulkApprove && l.Method == "POST");
        response.Links.ShouldContain(l => l.Rel == Rels.BulkReject && l.Method == "POST");
    }

    [Fact]
    public async Task ListTranslations_AsTranslator_OnTheFirstOfTwoPages_CarriesOnlyThePagerLinksThatLeadSomewhere()
    {
        // Arrange: two rows, one per page, so pager links exist.
        await SeedAsync(Row(1, "Aragorn", TranslationStatus.Draft), Row(2, "Boromir"));

        // Act
        PaginationResponse<TranslationListItemResponse> response =
            await GetHateoasAsync<PaginationResponse<TranslationListItemResponse>>(
                TranslatorClient(), "/api/v1/translations?page=1&pageSize=1");

        // Assert
        response.Links.ShouldContain(l => l.Rel == Rels.Self && l.Method == "GET");
        response.Links.ShouldContain(l => l.Rel == Rels.NextPage);
        response.Links.ShouldContain(l => l.Rel == Rels.LastPage);
        // On page 1 the backward jumps lead nowhere (#545).
        response.Links.ShouldNotContain(l => l.Rel == Rels.FirstPage);
        response.Links.ShouldNotContain(l => l.Rel == Rels.PreviousPage);
        response.Links.ShouldNotContain(l => l.Rel == Rels.BulkApprove || l.Rel == Rels.BulkReject);
    }

    [Fact]
    public async Task GetTranslation_AsReviewer_WithPendingPolish_DoesNotAdvertiseApprove()
    {
        // Arrange: the editor shows its approve button only for this link (#1488, #1368).
        Translation row = await SeedAsync(Row(1, "Aragorn", TranslationStatus.NeedsReview));

        // Act
        TranslationDetailResponse response = await GetHateoasAsync<TranslationDetailResponse>(
            ReviewerClient(), $"/api/v1/translations/{row.Id.Value}");

        // Assert
        response.Links.ShouldContain(l => l.Rel == Rels.Upsert);
        response.WaitingProposal.ShouldNotBeNull().Links.ShouldNotContain(l => l.Rel == Rels.Approve);
    }

    [Fact]
    public async Task ListTranslations_AsReviewer_AdvertisesNoDecision()
    {
        // Arrange
        Translation row = await SeedAsync(Row(1, "Aragorn", TranslationStatus.NeedsReview));

        // Act
        PaginationResponse<TranslationListItemResponse> response =
            await GetHateoasAsync<PaginationResponse<TranslationListItemResponse>>(
                ReviewerClient(), "/api/v1/translations");

        // Assert
        TranslationListItemResponse item = response.Items.First(i => i.Id == row.Id);
        item.Links.ShouldContain(l => l.Rel == Rels.Upsert);
        item.ProposalToApprove.ShouldNotBeNull().Links.ShouldNotContain(l => l.Rel == Rels.Approve);
        response.Links.ShouldNotContain(l => l.Rel == Rels.BulkApprove || l.Rel == Rels.BulkReject);
    }

    [Fact]
    public async Task ListTranslations_AsTranslator_ItemsDoNotAdvertiseApprove()
    {
        // Arrange
        Translation row = await SeedAsync(Row(1, "Aragorn", TranslationStatus.Draft));

        // Act
        PaginationResponse<TranslationListItemResponse> response =
            await GetHateoasAsync<PaginationResponse<TranslationListItemResponse>>(
                TranslatorClient(), "/api/v1/translations");

        // Assert
        TranslationListItemResponse item = response.Items.First(i => i.Id == row.Id);
        item.Links.ShouldContain(l => l.Rel == Rels.Self);
        item.Links.ShouldContain(l => l.Rel == Rels.Upsert);
        item.ProposalToApprove.ShouldNotBeNull().Links.ShouldNotContain(l => l.Rel == Rels.Approve);
        response.Links.ShouldNotContain(l => l.Rel == Rels.BulkApprove || l.Rel == Rels.BulkReject);
    }

    [Fact]
    public async Task ListTranslations_OnMiddlePage_ReturnsPreviousAndNextLinks()
    {
        // Arrange: three rows, one per page, so page 2 is a middle page.
        await SeedAsync(Row(1, "a"), Row(2, "b"), Row(3, "c"));

        // Act
        PaginationResponse<TranslationListItemResponse> response =
            await GetHateoasAsync<PaginationResponse<TranslationListItemResponse>>(
                AdminClient(), "/api/v1/translations?page=2&pageSize=1");

        // Assert
        response.Page.ShouldBe(2);
        response.Links.ShouldContain(l => l.Rel == Rels.Self);
        response.Links.ShouldContain(l => l.Rel == Rels.FirstPage);
        response.Links.ShouldContain(l => l.Rel == Rels.LastPage);
        response.Links.ShouldContain(l => l.Rel == Rels.PreviousPage);
        response.Links.ShouldContain(l => l.Rel == Rels.NextPage);
    }

    [Fact]
    public async Task ListTranslations_OnTheLastPage_OmitsTheForwardJumps()
    {
        // Arrange: three rows, one per page, so page 3 is the last page.
        await SeedAsync(Row(1, "a"), Row(2, "b"), Row(3, "c"));

        // Act
        PaginationResponse<TranslationListItemResponse> response =
            await GetHateoasAsync<PaginationResponse<TranslationListItemResponse>>(
                AdminClient(), "/api/v1/translations?page=3&pageSize=1");

        // Assert: the forward jumps lead nowhere (#545).
        response.Page.ShouldBe(3);
        response.Links.ShouldNotContain(l => l.Rel == Rels.LastPage);
        response.Links.ShouldNotContain(l => l.Rel == Rels.NextPage);
        response.Links.ShouldContain(l => l.Rel == Rels.FirstPage);
        response.Links.ShouldContain(l => l.Rel == Rels.PreviousPage);
    }

    [Fact]
    public async Task ListTranslations_PastTheLastPage_StillOffersBothAbsoluteJumpsBack()
    {
        // Arrange: an over-range page is reachable and must not be a dead end.
        await SeedAsync(Row(1, "a"), Row(2, "b"), Row(3, "c"));

        // Act
        PaginationResponse<TranslationListItemResponse> response =
            await GetHateoasAsync<PaginationResponse<TranslationListItemResponse>>(
                AdminClient(), "/api/v1/translations?page=99&pageSize=1");

        // Assert
        response.Items.ShouldBeEmpty();
        response.Links.ShouldContain(l => l.Rel == Rels.FirstPage);
        response.Links.ShouldContain(l => l.Rel == Rels.LastPage);
        response.Links.ShouldNotContain(l => l.Rel == Rels.NextPage);
    }

    [Fact]
    public async Task ListTranslations_PaginationLinks_PreserveTheSearchFilter()
    {
        // Arrange
        await SeedAsync(Row(1, "Frodo Baggins"), Row(2, "Samwise Gamgee"));

        // Act
        PaginationResponse<TranslationListItemResponse> response =
            await GetHateoasAsync<PaginationResponse<TranslationListItemResponse>>(
                AdminClient(), "/api/v1/translations?search=Frodo");

        // Assert
        LinkDto selfLink = response.Links.First(l => l.Rel == Rels.Self);
        selfLink.Href.ShouldContain("search=Frodo", Case.Insensitive);
    }

    [Fact]
    public async Task ListTranslations_PaginationLinks_PreserveTheFilterOnEveryPageLink()
    {
        // Arrange: three rows, one per page, so page 2 carries every page link.
        await SeedAsync(
            Row(1, "Gandalf the Grey"),
            Row(2, "Gandalf the White"),
            Row(3, "Gandalf Stormcrow"));

        // Act
        PaginationResponse<TranslationListItemResponse> response =
            await GetHateoasAsync<PaginationResponse<TranslationListItemResponse>>(
                AdminClient(), "/api/v1/translations?search=Gandalf&page=2&pageSize=1");

        // Assert
        response.Page.ShouldBe(2);
        response.Links.First(l => l.Rel == Rels.Self).Href.ShouldContain("search=Gandalf", Case.Insensitive);
        response.Links.First(l => l.Rel == Rels.FirstPage).Href.ShouldContain("search=Gandalf", Case.Insensitive);
        response.Links.First(l => l.Rel == Rels.LastPage).Href.ShouldContain("search=Gandalf", Case.Insensitive);
        response.Links.First(l => l.Rel == Rels.PreviousPage).Href.ShouldContain("search=Gandalf", Case.Insensitive);
        response.Links.First(l => l.Rel == Rels.NextPage).Href.ShouldContain("search=Gandalf", Case.Insensitive);
    }

    [Fact]
    public async Task ListTranslations_PaginationLinks_PreserveTheConflictsOnlyFilter()
    {
        // Arrange: three rows of one English text with three Polish texts, one per page (#1347).
        await SeedAsync(
            Row(1, "Stout-axe[D]", TranslationStatus.Draft, polish: "Topór wojenny"),
            Row(2, "Stout-axe[D]", TranslationStatus.Draft, polish: "Krzepki Topornik"),
            Row(3, "Stout-axe[D]", TranslationStatus.Draft, polish: "Wytrzymały topór"),
            Row(4, "Dwarf[D]", TranslationStatus.Draft));

        // Act
        PaginationResponse<TranslationListItemResponse> response =
            await GetHateoasAsync<PaginationResponse<TranslationListItemResponse>>(
                AdminClient(), "/api/v1/translations?conflictsOnly=true&page=2&pageSize=1");

        // Assert
        response.TotalCount.ShouldBe(3);
        foreach (string rel in new[] { Rels.Self, Rels.FirstPage, Rels.LastPage, Rels.PreviousPage, Rels.NextPage })
        {
            response.Links.First(l => l.Rel == rel).Href.ShouldContain("conflictsOnly=true", Case.Insensitive);
        }
    }

    [Fact]
    public async Task ListTranslations_PaginationLinks_PreserveMine()
    {
        // Arrange: three rows the caller saved, one per page (#1491).
        await SeedAsync(
            Row(1, "a", TranslationStatus.Draft),
            Row(2, "b", TranslationStatus.Draft),
            Row(3, "c", TranslationStatus.Draft));
        HttpClient seederClient = _factory.CreateClient();
        seederClient.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            TranslationSystemApiFactory.CreateAccessToken(
                AuthConstants.Roles.Translator, AuthConstants.Scopes.Api, _seederSubject));

        // Act
        PaginationResponse<TranslationListItemResponse> response =
            await GetHateoasAsync<PaginationResponse<TranslationListItemResponse>>(
                seederClient, "/api/v1/translations?mine=true&page=2&pageSize=1");

        // Assert
        response.TotalCount.ShouldBe(3);
        foreach (string rel in new[] { Rels.Self, Rels.FirstPage, Rels.LastPage, Rels.PreviousPage, Rels.NextPage })
        {
            response.Links.First(l => l.Rel == rel).Href.ShouldContain("mine=true", Case.Insensitive);
        }
    }

    [Fact]
    public async Task ListTranslations_PaginationLinks_LeaveOutTheConflictsOnlyFilterWhenItIsOff()
    {
        // Arrange
        await SeedAsync(Row(1, "a"), Row(2, "b"), Row(3, "c"));

        // Act
        PaginationResponse<TranslationListItemResponse> response =
            await GetHateoasAsync<PaginationResponse<TranslationListItemResponse>>(
                AdminClient(), "/api/v1/translations?conflictsOnly=false&page=2&pageSize=1");

        // Assert
        response.Links.ShouldAllBe(link => !link.Href.Contains("conflictsOnly", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ListTranslations_PaginationLinks_PreserveTheMatchMode()
    {
        // Arrange: three rows whose whole text is the term, one per page (#1477).
        await SeedAsync(Row(1, "Ring"), Row(2, "ring"), Row(3, "Ring[E]"), Row(4, "bring"));

        // Act
        PaginationResponse<TranslationListItemResponse> response =
            await GetHateoasAsync<PaginationResponse<TranslationListItemResponse>>(
                AdminClient(), "/api/v1/translations?search=ring&match=WholeText&page=2&pageSize=1");

        // Assert
        response.TotalCount.ShouldBe(3);
        foreach (string rel in new[] { Rels.Self, Rels.FirstPage, Rels.LastPage, Rels.PreviousPage, Rels.NextPage })
        {
            response.Links.First(l => l.Rel == rel).Href.ShouldContain("match=WholeText", Case.Insensitive);
        }
    }

    [Fact]
    public async Task ListTranslations_PaginationLinks_LeaveOutTheContainsMode()
    {
        // Arrange: Contains is the default, so a link with no match keeps its meaning.
        await SeedAsync(Row(1, "Ring a"), Row(2, "Ring b"), Row(3, "Ring c"));

        // Act
        PaginationResponse<TranslationListItemResponse> response =
            await GetHateoasAsync<PaginationResponse<TranslationListItemResponse>>(
                AdminClient(), "/api/v1/translations?search=ring&match=Contains&page=2&pageSize=1");

        // Assert
        response.TotalCount.ShouldBe(3);
        response.Links.ShouldAllBe(link => !link.Href.Contains("match=", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ListTranslations_PaginationLinks_PreserveTheActiveSort()
    {
        // Arrange: three rows, one per page, so page 2 carries every page link.
        await SeedAsync(Row(1, "a"), Row(2, "b"), Row(3, "c"));

        // Act
        PaginationResponse<TranslationListItemResponse> response =
            await GetHateoasAsync<PaginationResponse<TranslationListItemResponse>>(
                AdminClient(), "/api/v1/translations?sort=gossipId:desc&page=2&pageSize=1");

        // Assert: the colon may be URL-encoded, so only the key is matched.
        response.Page.ShouldBe(2);
        response.Links.First(l => l.Rel == Rels.Self).Href.ShouldContain("sort=gossipId", Case.Insensitive);
        response.Links.First(l => l.Rel == Rels.FirstPage).Href.ShouldContain("sort=gossipId", Case.Insensitive);
        response.Links.First(l => l.Rel == Rels.LastPage).Href.ShouldContain("sort=gossipId", Case.Insensitive);
        response.Links.First(l => l.Rel == Rels.PreviousPage).Href.ShouldContain("sort=gossipId", Case.Insensitive);
        response.Links.First(l => l.Rel == Rels.NextPage).Href.ShouldContain("sort=gossipId", Case.Insensitive);
    }

    [Fact]
    public async Task ListTranslations_PaginationLinks_CarryTheClampedPaging()
    {
        // Arrange: the links take the page size from the request record, which clamps it (#1478).
        await SeedAsync(Row(1, "a"));

        // Act
        PaginationResponse<TranslationListItemResponse> response =
            await GetHateoasAsync<PaginationResponse<TranslationListItemResponse>>(
                AdminClient(), "/api/v1/translations?page=0&pageSize=500");

        // Assert: the link names the page the caller got, not the one asked for.
        response.Page.ShouldBe(1);
        response.PageSize.ShouldBe(100);
        response.Links.First(l => l.Rel == Rels.Self).Href.ShouldEndWith("/api/v1/translations?page=1&pageSize=100");
    }

    [Fact]
    public async Task ListTranslations_PlainJson_OmitsItemAndPaginationLinks()
    {
        // Arrange
        Translation row = await SeedAsync(Row(1, "Aragorn", TranslationStatus.Draft));
        using HttpRequestMessage request = new(HttpMethod.Get, "/api/v1/translations");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(MediaTypes.Json));

        // Act
        HttpResponseMessage httpResponse = await AdminClient().SendAsync(request);
        PaginationResponse<TranslationListItemResponse> response =
            (await httpResponse.Content.ReadFromJsonAsync<PaginationResponse<TranslationListItemResponse>>(JsonOptions))!;

        // Assert
        response.Links.Count.ShouldBe(0);
        response.Items.First(i => i.Id == row.Id).Links.Count.ShouldBe(0);
    }

    private async Task<T> GetHateoasAsync<T>(HttpClient client, string url) where T : class
    {
        using HttpRequestMessage request = new(HttpMethod.Get, url);
        request.Headers.Accept.Clear();
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(MediaTypes.HateoasJson));

        HttpResponseMessage response = await client.SendAsync(request);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType.ShouldNotBeNull().MediaType.ShouldBe(MediaTypes.HateoasJson);

        return (await response.Content.ReadFromJsonAsync<T>(JsonOptions))!;
    }

    private HttpClient AdminClient() => ClientForRole(AuthConstants.Roles.Admin);

    private HttpClient TranslatorClient() => ClientForRole(AuthConstants.Roles.Translator);

    private HttpClient ReviewerClient()
    {
        HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            TranslationSystemApiFactory.CreateAccessTokenWithRoles(
                Guid.NewGuid(), AuthConstants.Roles.Translator, AuthConstants.Roles.Reviewer));
        return client;
    }

    private HttpClient ClientForRole(string role)
    {
        HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TranslationSystemApiFactory.CreateAccessToken(role));
        return client;
    }

    private async Task<Translation> SeedAsync(params Translation[] rows)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        dbContext.Translations.AddRange(rows);
        await dbContext.SaveChangesAsync();
        await RunSeedStepsAsync(dbContext, rows);
        return rows[0];
    }

    private Translation Row(
        int gossipId,
        string source,
        TranslationStatus status = TranslationStatus.Untranslated,
        bool removed = false,
        string polish = "Polski tekst")
    {
        Translation row = Translation.Create(
            FragmentKey.Create(FileId, gossipId).Value,
            TranslationSource.Create(source, null, null).Value,
            _versionId,
            Now).Value;

        AddSeedStep(row, async (dbContext, seeded) =>
        {
            switch (status)
            {
                case TranslationStatus.Draft:
                    await dbContext.SeedProposalAsync(seeded, polish, _seederId, Now);
                    break;
                case TranslationStatus.NeedsReview:
                    await dbContext.SeedProposalAsync(seeded, polish, _seederId, Now);
                    seeded.ApplySourceChange(TranslationSource.Create($"{source} (reworded)", null, null).Value, _versionId, Now);
                    break;
                case TranslationStatus.Approved:
                    await dbContext.SeedApprovedTextAsync(seeded, polish, _seederId, _seederId, Now);
                    break;
            }

            if (removed)
            {
                seeded.MarkRemoved(_versionId, Now);
            }
        });

        return row;
    }

    private async Task ChangeTheEnglishAsync(TranslationId id, string english = "Aragorn (reworded)")
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = await dbContext.Translations.SingleAsync(translation => translation.Id == id);
        row.ApplySourceChange(TranslationSource.Create(english, null, null).Value, _versionId, Now.AddHours(1));
        await dbContext.SaveChangesAsync();
    }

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

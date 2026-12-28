using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.SharedKernel.Authorization;
using LotroKoniecDev.SharedKernel.StronglyTypedIds;
using LotroKoniecDev.TranslationSystem.Contracts.CatalogEntries;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.CatalogEntries;

[Collection("TranslationApi")]
public sealed class GetCatalogEntryTests : IAsyncLifetime
{
    private const int FileId = 620756992;
    private const int QuestDid = 1879048439;
    private const string QuestRoute = "/api/v1/catalog-entries/Quest/1879048439";
    private const string AuthorName = "Quentin Author";
    private const string ApproverName = "Rosalind Approver";
    private static readonly DateTimeOffset Now = new(2026, 12, 25, 12, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly TranslationSystemApiFactory _factory;
    private readonly Guid _authorSubject = Guid.NewGuid();
    private readonly Guid _approverSubject = Guid.NewGuid();
    private GameVersionId _versionId;
    private TranslatorId _authorId;
    private TranslatorId _approverId;

    public async Task InitializeAsync()
    {
        await _factory.ResetDatabaseAsync(
            "TRUNCATE translation.\"Translations\", translation.\"GameVersions\", translation.\"Translators\" CASCADE;");

        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();

        GameVersion gameVersion = GameVersion.Create(LotroNotationVersion.Create("50.4").Value, Now, []).Value;
        Translator author = NewTranslator(_authorSubject, AuthorName);
        Translator approver = NewTranslator(_approverSubject, ApproverName);
        dbContext.GameVersions.Add(gameVersion);
        dbContext.Translators.AddRange(author, approver);

        await dbContext.SaveChangesAsync();
        _versionId = gameVersion.Id;
        _authorId = author.Id;
        _approverId = approver.Id;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Get_ExistingEntry_ShouldReturnItsHeaderAndItsSlotsInTheirOrder()
    {
        // Arrange: EF groups the slots by their ids, which are in the order of creation. So the stored order is
        // turned around, and only a sort by SortOrder gives the expected one.
        await SeedEntryAsync(
            CatalogKind.Quest,
            QuestDid,
            [("ObjectiveDialog", 2, FileId, 3), ("Objective", 1, FileId, 2), ("Name", null, FileId, 1)],
            category: "Shire",
            level: -2);
        await _factory.ExecuteSqlAsync("UPDATE translation.\"CatalogTextSlots\" SET \"SortOrder\" = 100 - \"SortOrder\";");

        // Act
        CatalogEntryDetailResponse entry = await GetEntryAsync(QuestRoute);

        // Assert
        (entry.Did, entry.Kind, entry.Name, entry.Category, entry.Level)
            .ShouldBe((QuestDid, "Quest", "The Bird and Baby", "Shire", -2));
        entry.Slots.Select(slot => (slot.SortOrder, slot.Role, slot.ObjectiveIndex, slot.FileId, slot.GossipId)).ShouldBe(
        [
            (98, "Name", null, FileId, 1L),
            (99, "Objective", 1, FileId, 2L),
            (100, "ObjectiveDialog", 2, FileId, 3L)
        ]);
    }

    [Theory]
    [InlineData("quest")]
    [InlineData("QUEST")]
    [InlineData("qUeSt")]
    public async Task Get_KindInAnotherLetterCase_ShouldFindTheEntryAndReturnTheStoredKind(string kind)
    {
        // Arrange
        await SeedEntryAsync(CatalogKind.Quest, QuestDid, [("Name", null, FileId, 1)]);

        // Act
        CatalogEntryDetailResponse entry = await GetEntryAsync($"/api/v1/catalog-entries/{kind}/{QuestDid}");

        // Assert
        entry.Kind.ShouldBe("Quest");
        LinkDto self = entry.Links.ShouldHaveSingleItem();
        new Uri(self.Href).AbsolutePath.ShouldBe(QuestRoute);
    }

    [Theory]
    [InlineData("Quest", 1)]
    [InlineData("Deed", 2)]
    public async Task Get_OneDidUnderTwoKinds_ShouldReturnTheEntryOfTheAskedKind(string kind, long expectedGossipId)
    {
        // Arrange: a DID alone does not name an entry (ADR-0086).
        await SeedEntryAsync(CatalogKind.Quest, QuestDid, [("Name", null, FileId, 1)]);
        await SeedEntryAsync(CatalogKind.Deed, QuestDid, [("Name", null, FileId, 2)]);

        // Act
        CatalogEntryDetailResponse entry = await GetEntryAsync($"/api/v1/catalog-entries/{kind}/{QuestDid}");

        // Assert
        entry.Kind.ShouldBe(kind);
        entry.Slots.ShouldHaveSingleItem().GossipId.ShouldBe(expectedGossipId);
    }

    [Fact]
    public async Task Get_KindThisReleaseDoesNotKnow_ShouldReturnItAsText()
    {
        // Arrange: after a rollback, rows that a newer release imported are still there (ADR-0086 §7).
        await SeedEntryAsync(CatalogKind.Quest, QuestDid, [("Name", null, FileId, 1)]);
        await _factory.ExecuteSqlAsync("UPDATE translation.\"CatalogEntries\" SET \"Kind\" = 'NewerKind';");

        // Act
        CatalogEntryDetailResponse entry = await GetEntryAsync($"/api/v1/catalog-entries/newerkind/{QuestDid}");

        // Assert
        entry.Kind.ShouldBe("NewerKind");
    }

    [Theory]
    [InlineData("Quest", 1879048440)]
    [InlineData("Deed", 1879048439)]
    [InlineData("NoSuchKind", 1879048439)]
    [InlineData("Quest", 0)]
    [InlineData("Quest", -5)]
    [InlineData("Quest", int.MaxValue)]
    public async Task Get_KindAndDidOfNoEntry_ShouldReturn404(string kind, int did)
    {
        // Arrange
        await SeedEntryAsync(CatalogKind.Quest, QuestDid, [("Name", null, FileId, 1)]);

        // Act
        HttpResponseMessage response = await _factory.CreateClient().GetAsync($"/api/v1/catalog-entries/{kind}/{did}");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        JsonNode problem = JsonNode.Parse(await response.Content.ReadAsStringAsync()).ShouldNotBeNull();
        problem["errorCode"].ShouldNotBeNull().GetValue<string>().ShouldBe("CatalogEntry.NotFound");
    }

    [Theory]
    [InlineData("abc")]
    [InlineData("1879048439.5")]
    [InlineData("2147483648")]
    public async Task Get_DidThatIsNoInteger_ShouldReturn404(string did)
    {
        // Arrange: signed in, because a caller with no token gets 401 for every address that matches no endpoint.
        using HttpClient client = ClientWith(TokenOf("translator"));

        // Act
        HttpResponseMessage response = await client.GetAsync($"/api/v1/catalog-entries/Quest/{did}");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Get_TextsWithoutALiveRow_ShouldKeepTheSlotsWithNoTranslation()
    {
        // Arrange: we never had the first row, and an import removed the second. The other two rows share one
        // half of the missing key each, so a join on one half would find them.
        await SeedRowAsync(gossipId: 2, TranslationStatus.Draft, removed: true);
        await SeedRowAsync(gossipId: 3, TranslationStatus.Draft);
        await SeedRowAsync(gossipId: 1, TranslationStatus.Draft, fileId: FileId + 1);
        await SeedEntryAsync(
            CatalogKind.Quest, QuestDid, [("Name", null, FileId, 1), ("Description", null, FileId, 2)]);

        // Act
        CatalogEntryDetailResponse entry = await GetEntryAsync(QuestRoute);

        // Assert
        entry.Slots.Select(slot => (slot.Role, slot.Translation)).ShouldBe([("Name", null), ("Description", null)]);
        entry.Progress.ShouldBe(new CatalogEntryProgressResponse(
            TotalSlots: 0, Approved: 0, Draft: 0, NeedsReview: 0, Untranslated: 0, MissingSlots: 2));
    }

    [Fact]
    public async Task Get_RowsInEveryState_ShouldShowEachRowAndCountItsState()
    {
        // Arrange: the text of the second row is live, so a newer proposal that waits does not change its state.
        await SeedRowAsync(gossipId: 1, TranslationStatus.Approved);
        await SeedRowAsync(gossipId: 2, TranslationStatus.Approved, waitingCorrection: "Poprawiony tekst");
        await SeedRowAsync(gossipId: 3, TranslationStatus.Draft);
        await SeedRowAsync(gossipId: 4, TranslationStatus.NeedsReview);
        await SeedRowAsync(gossipId: 5, TranslationStatus.Untranslated);
        await SeedRowAsync(gossipId: 6, TranslationStatus.NothingToTranslate);
        await SeedEntryAsync(
            CatalogKind.Quest, QuestDid, [.. Enumerable.Range(1, 7).Select(id => ("Objective", (int?)null, FileId, (long)id))]);

        // Act
        CatalogEntryDetailResponse entry = await GetEntryAsync(QuestRoute);

        // Assert
        entry.Slots.Select(slot => slot.Translation?.Status).ShouldBe(
        [
            TranslationStatus.Approved,
            TranslationStatus.Approved,
            TranslationStatus.Draft,
            TranslationStatus.NeedsReview,
            TranslationStatus.Untranslated,
            TranslationStatus.NothingToTranslate,
            null
        ]);
        entry.Progress.ShouldBe(new CatalogEntryProgressResponse(
            TotalSlots: 5, Approved: 2, Draft: 1, NeedsReview: 1, Untranslated: 1, MissingSlots: 1));
    }

    [Fact]
    public async Task Get_OneRowInTwoSlots_ShouldShowAndCountItInBoth()
    {
        // Arrange
        Translation row = await SeedRowAsync(gossipId: 1, TranslationStatus.Approved);
        await SeedEntryAsync(
            CatalogKind.Quest, QuestDid, [("Objective", 1, FileId, 1), ("Objective", 2, FileId, 1)]);

        // Act
        CatalogEntryDetailResponse entry = await GetEntryAsync(QuestRoute);

        // Assert
        entry.Slots.Select(slot => slot.Translation?.Id).ShouldBe([row.Id, row.Id]);
        entry.Progress.Approved.ShouldBe(2);
        entry.Progress.TotalSlots.ShouldBe(2);
    }

    [Theory]
    [InlineData("admin")]
    [InlineData("translator")]
    [InlineData("none")]
    [InlineData("service")]
    public async Task Get_AnyCaller_ShouldShowEachRowExactlyAsTheTranslationListDoes(string callerKind)
    {
        // Arrange: raw JSON, so a field that is added to the list later is compared too. Only the place differs:
        // it is a position in the list. The rows show all three kinds of proposal to approve, and none.
        await SeedRowAsync(gossipId: 1, TranslationStatus.Draft);
        await SeedRowAsync(gossipId: 2, TranslationStatus.Approved, waitingCorrection: "Poprawiony tekst");
        await SeedRowAsync(gossipId: 3, TranslationStatus.NeedsReview);
        await SeedRowAsync(gossipId: 4, TranslationStatus.Untranslated);
        await SeedEntryAsync(
            CatalogKind.Quest, QuestDid, [.. Enumerable.Range(1, 4).Select(id => ("Objective", (int?)null, FileId, (long)id))]);
        using HttpClient client = ClientWith(TokenOf(callerKind));

        // Act
        JsonNode list = await GetHateoasJsonAsync(client, "/api/v1/translations");
        JsonNode entry = await GetHateoasJsonAsync(client, QuestRoute);

        // Assert
        JsonObject[] items = [.. list["items"].ShouldNotBeNull().AsArray().Select(item => item.ShouldNotBeNull().AsObject())];
        JsonObject[] translations =
        [
            .. entry["slots"].ShouldNotBeNull().AsArray()
                .Select(slot => slot.ShouldNotBeNull()["translation"].ShouldNotBeNull().AsObject())
        ];
        items.ShouldAllBe(item => item["place"] != null);
        translations.ShouldAllBe(translation => translation.ContainsKey("place") && translation["place"] == null);
        foreach (JsonObject item in items.Concat(translations))
        {
            item.Remove("place");
        }

        items.Length.ShouldBe(4);
        translations.Select(translation => translation.ToJsonString()).ShouldBe(items.Select(item => item.ToJsonString()));
    }

    [Theory]
    [InlineData("none")]
    [InlineData("expired")]
    [InlineData("unknown-key")]
    [InlineData("malformed")]
    [InlineData("service")]
    public async Task Get_CallerWithNoUser_ShouldServeEveryRowWithoutAnyPerson(string callerKind)
    {
        // Arrange: the expired token names the author, and the valid service token names a client, not a user (#1543).
        await SeedRowAsync(gossipId: 1, TranslationStatus.Approved);
        await SeedRowAsync(gossipId: 2, TranslationStatus.Approved, waitingCorrection: "Poprawiony tekst");
        await SeedEntryAsync(
            CatalogKind.Quest, QuestDid, [("Name", null, FileId, 1), ("Description", null, FileId, 2)]);
        using HttpClient client = ClientWith(TokenOf(callerKind));

        // Act
        HttpResponseMessage response = await client.GetAsync(QuestRoute);
        string body = await response.Content.ReadAsStringAsync();

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        CatalogEntryDetailResponse entry = JsonSerializer.Deserialize<CatalogEntryDetailResponse>(body, JsonOptions).ShouldNotBeNull();
        entry.Slots[0].Translation.ShouldNotBeNull().Submitter.ShouldBeNull();
        entry.Slots[1].Translation.ShouldNotBeNull().ProposalToApprove.ShouldNotBeNull().Author.ShouldBeNull();
        body.ShouldNotContain(AuthorName, Case.Insensitive);
        body.ShouldNotContain(ApproverName, Case.Insensitive);
        body.ShouldNotContain(_authorId.ToString(), Case.Insensitive);
        body.ShouldNotContain(_approverId.ToString(), Case.Insensitive);
        body.ShouldNotContain(_authorSubject.ToString(), Case.Insensitive);
        body.ShouldNotContain(_approverSubject.ToString(), Case.Insensitive);
    }

    [Theory]
    [InlineData("translator")]
    [InlineData("admin")]
    [InlineData("reviewer")]
    [InlineData("unknown-role")]
    public async Task Get_SignedInCallerOfAnyRole_ShouldNameTheAuthor(string callerKind)
    {
        // Arrange
        await SeedRowAsync(gossipId: 1, TranslationStatus.Draft);
        await SeedEntryAsync(CatalogKind.Quest, QuestDid, [("Name", null, FileId, 1)]);
        using HttpClient client = ClientWith(TokenOf(callerKind));

        // Act
        CatalogEntryDetailResponse entry =
            (await client.GetFromJsonAsync<CatalogEntryDetailResponse>(QuestRoute, JsonOptions)).ShouldNotBeNull();

        // Assert
        TranslationListItemResponse translation = entry.Slots.ShouldHaveSingleItem().Translation.ShouldNotBeNull();
        translation.Submitter.ShouldBe(new TranslatorSummaryResponse(_authorId, AuthorName));
    }

    [Theory]
    [InlineData("none", new[] { Rels.Self })]
    [InlineData("translator", new[] { Rels.Self })]
    [InlineData("reviewer", new[] { Rels.Self })]
    [InlineData("admin", new[] { Rels.Self, Rels.BulkApprove })]
    public async Task Get_AsHypermedia_ShouldOfferTheBulkApproveOnlyToAnAdmin(string callerKind, string[] expectedRels)
    {
        // Arrange
        await SeedEntryAsync(CatalogKind.Quest, QuestDid, [("Name", null, FileId, 1)]);
        using HttpClient client = ClientWith(TokenOf(callerKind));

        // Act
        JsonNode entry = await GetHateoasJsonAsync(client, QuestRoute);

        // Assert
        entry["links"].ShouldNotBeNull().AsArray()
            .Select(link => link.ShouldNotBeNull()["rel"].ShouldNotBeNull().GetValue<string>())
            .ShouldBe(expectedRels);
    }

    [Fact]
    public async Task Get_AsPlainJson_ShouldCarryNoLinks()
    {
        // Arrange
        await SeedRowAsync(gossipId: 1, TranslationStatus.Draft);
        await SeedEntryAsync(CatalogKind.Quest, QuestDid, [("Name", null, FileId, 1)]);
        using HttpClient client = ClientWith(TokenOf("admin"));

        // Act
        string body = await client.GetStringAsync(QuestRoute);

        // Assert
        body.ShouldNotContain("\"links\"");
    }

    [Fact]
    public async Task Get_ExistingEntry_ShouldNotShowOurOwnIdOfIt()
    {
        // Arrange: it changes on every import, so no client may keep it (ADR-0086 §3).
        CatalogEntry entry = await SeedEntryAsync(CatalogKind.Quest, QuestDid, [("Name", null, FileId, 1)]);
        using HttpClient client = ClientWith(TokenOf("admin"));

        // Act
        JsonNode body = await GetHateoasJsonAsync(client, QuestRoute);

        // Assert
        body.ToJsonString().ShouldNotContain(entry.Id.Value.ToString(), Case.Insensitive);
    }

    [Fact]
    public async Task Get_ExistingEntry_ShouldReadAllOfItInOneStatement()
    {
        // Arrange: with two statements, an import in between gives an entry with no texts (ADR-0086 §3), and a
        // ROW_NUMBER would number every live translation first.
        await SeedRowAsync(gossipId: 1, TranslationStatus.Approved, waitingCorrection: "Poprawiony tekst");
        await SeedEntryAsync(
            CatalogKind.Quest, QuestDid, [("Name", null, FileId, 1), ("Description", null, FileId, 2)]);
        _factory.ReadContextSqlRecorder.Clear();

        // Act
        CatalogEntryDetailResponse entry = await GetEntryAsync(QuestRoute);

        // Assert
        entry.Slots.Count.ShouldBe(2);
        string statement = _factory.ReadContextSqlRecorder.Commands.ShouldHaveSingleItem();
        statement.ShouldNotContain("ROW_NUMBER", Case.Insensitive);
    }

    [Fact]
    public async Task Get_ExistingEntry_ShouldWriteNothing()
    {
        // Arrange: the catalog never changes a translation (spec 0008).
        await SeedRowAsync(gossipId: 1, TranslationStatus.Draft);
        await SeedEntryAsync(CatalogKind.Quest, QuestDid, [("Name", null, FileId, 1)]);
        _factory.WriteContextSqlRecorder.Clear();

        // Act
        CatalogEntryDetailResponse entry = await GetEntryAsync(QuestRoute);

        // Assert
        entry.Slots.ShouldHaveSingleItem().Translation.ShouldNotBeNull();
        _factory.WriteContextSqlRecorder.Commands.ShouldBeEmpty();
    }

    public GetCatalogEntryTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    private static Translator NewTranslator(Guid subject, string displayName) =>
        Translator.Create(IdentityId.Create(subject), DisplayName.Create(displayName).Value, email: null, Now).Value;

    private string? TokenOf(string callerKind) => callerKind switch
    {
        "none" => null,
        "expired" => TranslationSystemApiFactory.CreateExpiredAccessToken(_authorSubject),
        "unknown-key" => TranslationSystemApiFactory.CreateTokenSignedWithUnknownKey(),
        "malformed" => "not-a-jwt",
        "service" => TranslationSystemApiFactory.CreateServiceAccessToken(),
        "translator" => TranslationSystemApiFactory.CreateAccessToken(AuthConstants.Roles.Translator),
        "admin" => TranslationSystemApiFactory.CreateAccessToken(AuthConstants.Roles.Admin),
        "reviewer" => TranslationSystemApiFactory.CreateAccessTokenWithRoles(
            Guid.NewGuid(), AuthConstants.Roles.Translator, AuthConstants.Roles.Reviewer),
        "unknown-role" => TranslationSystemApiFactory.CreateAccessToken("NotARole"),
        _ => throw new ArgumentOutOfRangeException(nameof(callerKind), callerKind, null)
    };

    private HttpClient ClientWith(string? token)
    {
        HttpClient client = _factory.CreateClient();
        if (token is not null)
        {
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return client;
    }

    /// <summary>As a visitor, with links.</summary>
    private async Task<CatalogEntryDetailResponse> GetEntryAsync(string route) =>
        (await GetHateoasJsonAsync(_factory.CreateClient(), route))
        .Deserialize<CatalogEntryDetailResponse>(JsonOptions).ShouldNotBeNull();

    private static async Task<JsonNode> GetHateoasJsonAsync(HttpClient client, string route)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, route);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(MediaTypes.HateoasJson));

        using HttpResponseMessage response = await client.SendAsync(request);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);

        return JsonNode.Parse(await response.Content.ReadAsStringAsync()).ShouldNotBeNull();
    }

    private async Task<CatalogEntry> SeedEntryAsync(
        CatalogKind kind,
        int did,
        (string Role, int? ObjectiveIndex, int FileId, long GossipId)[] texts,
        string? category = null,
        int? level = null)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        return await dbContext.SeedCatalogEntryAsync(kind, did, "The Bird and Baby", texts, category, level);
    }

    /// <summary>A row in <paramref name="status"/>. The author wrote each of its texts, and the approver approved it.</summary>
    /// <param name="waitingCorrection">A newer text that waits on top of the row's state.</param>
    private async Task<Translation> SeedRowAsync(
        long gossipId,
        TranslationStatus status,
        string? waitingCorrection = null,
        bool removed = false,
        int fileId = FileId)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        string source = status is TranslationStatus.NothingToTranslate ? "TBD" : $"Text {gossipId}";
        Translation row = Translation.Create(
            FragmentKey.Create(fileId, gossipId).Value,
            TranslationSource.Create(source, null, null).Value,
            _versionId,
            Now).Value;
        await dbContext.SaveRowFirstAsync(row);

        switch (status)
        {
            case TranslationStatus.Draft:
                await dbContext.SeedProposalAsync(row, "Polski tekst", _authorId, Now);
                break;
            case TranslationStatus.Approved:
                await dbContext.SeedApprovedTextAsync(row, "Polski tekst", _authorId, _approverId, Now);
                break;
            case TranslationStatus.NeedsReview:
                await dbContext.SeedApprovedTextAsync(row, "Polski tekst", _authorId, _approverId, Now);
                row.ApplySourceChange(TranslationSource.Create($"{source}, reworded", null, null).Value, _versionId, Now);
                break;
        }

        if (waitingCorrection is not null)
        {
            await dbContext.SeedProposalAsync(row, waitingCorrection, _authorId, Now);
        }

        if (removed)
        {
            row.MarkRemoved(_versionId, Now);
        }

        await dbContext.SaveChangesAsync();
        return row;
    }
}

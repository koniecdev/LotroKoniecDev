using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.SharedKernel.Authorization;
using LotroKoniecDev.SharedKernel.StronglyTypedIds;
using LotroKoniecDev.TranslationSystem.API.Features.Translations;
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

/// <summary>
/// The editor's same-text panel (#1347) against real PostgreSQL, where the grouped count with a distinct
/// inside must translate to SQL.
/// </summary>
[Collection("TranslationApi")]
public sealed class ListSameSourceTextTranslationsTests : IAsyncLifetime
{
    private const int FileId = 620756996;
    private const string SourceText = "Stout-axe[D]";
    private const string SeederDisplayName = "Seed Author";
    private static readonly DateTimeOffset Now = new(2026, 11, 12, 0, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly TranslationSystemApiFactory _factory;
    private readonly Dictionary<TranslationId, Func<ApplicationWriteDbContext, Translation, Task>> _seedSteps = [];
    private GameVersionId _versionId;
    private TranslatorId _seederId;

    public async Task InitializeAsync()
    {
        await _factory.ResetDatabaseAsync(
            "TRUNCATE translation.\"Translations\", translation.\"GameVersions\", translation.\"Translators\" CASCADE;");

        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();

        GameVersion gameVersion = GameVersion.Create(LotroNotationVersion.Create("48.0").Value, Now, []).Value;
        dbContext.GameVersions.Add(gameVersion);

        Translator seeder = Translator.Create(
            IdentityId.Create(), DisplayName.Create(SeederDisplayName).Value, email: null, Now).Value;
        dbContext.Translators.Add(seeder);

        await dbContext.SaveChangesAsync();
        _versionId = gameVersion.Id;
        _seederId = seeder.Id;
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task Get_ForTheTicketsExampleRows_ShouldListTheOtherTwoWithTheirSaverAndWarn()
    {
        // Arrange: the three rows of #1347, one approved and two drafts, each with other Polish.
        Translation approved = Row(49821557, SourceText, "Topór wojenny", approve: true);
        await SeedAsync(
            approved,
            Row(127768437, SourceText, "Krzepki Topornik"),
            Row(204170133, SourceText, "Wytrzymały topór"),
            Row(1, "Dwarf[D]", "Krasnolud"));

        // Act
        HttpResponseMessage response = await TranslatorClient().GetAsync(SameSourceTextUri(approved.Id));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        SameSourceTextTranslationsResponse body =
            (await response.Content.ReadFromJsonAsync<SameSourceTextTranslationsResponse>(JsonOptions))!;
        body.TotalCount.ShouldBe(2);
        body.HasConflictingTranslations.ShouldBeTrue();
        body.Items.Select(item => (item.GossipId, item.TranslatedText, item.Status))
            .ShouldBe([
                (127768437L, "Krzepki Topornik", TranslationStatus.Draft),
                (204170133L, "Wytrzymały topór", TranslationStatus.Draft)
            ]);
        body.Items.ShouldAllBe(item => item.FileId == FileId);
        body.Items.ShouldAllBe(item => item.Submitter != null && item.Submitter.DisplayName == SeederDisplayName);
    }

    [Fact]
    public async Task Get_ShouldPutRowsWithPolishFirstThenOrderByGossipId()
    {
        // Arrange: the untranslated rows have the lower GossipIds, so plain key order would put them first.
        Translation row = Row(10, SourceText, "Topór wojenny");
        await SeedAsync(
            row,
            Row(2, SourceText, polish: null),
            Row(4, SourceText, polish: null),
            Row(3, SourceText, "Topór wojenny"),
            Row(5, SourceText, "Krzepki Topornik"));

        // Act
        HttpResponseMessage response = await TranslatorClient().GetAsync(SameSourceTextUri(row.Id));

        // Assert
        SameSourceTextTranslationsResponse body =
            (await response.Content.ReadFromJsonAsync<SameSourceTextTranslationsResponse>(JsonOptions))!;
        body.Items.Select(item => item.GossipId).ShouldBe([3L, 5L, 2L, 4L]);
    }

    [Fact]
    public async Task Get_WhenTheEnglishIsUnique_ShouldReturnAnEmptyList()
    {
        // Arrange: a text that differs only in its grammar tag is another text.
        Translation row = Row(1, SourceText, "Topór wojenny");
        await SeedAsync(row, Row(2, "Stout-axe[m]", "Krzepki Topornik"));

        // Act
        HttpResponseMessage response = await TranslatorClient().GetAsync(SameSourceTextUri(row.Id));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        SameSourceTextTranslationsResponse body =
            (await response.Content.ReadFromJsonAsync<SameSourceTextTranslationsResponse>(JsonOptions))!;
        body.Items.ShouldBeEmpty();
        body.TotalCount.ShouldBe(0);
        body.HasConflictingTranslations.ShouldBeFalse();
    }

    [Fact]
    public async Task Get_WhenTwinsAgreeOrAreUntranslated_ShouldNotWarn()
    {
        // Arrange: an untranslated twin has no Polish, which is not a different Polish.
        Translation row = Row(1, SourceText, "Topór wojenny");
        await SeedAsync(row, Row(2, SourceText, "Topór wojenny"), Row(3, SourceText, polish: null));

        // Act
        HttpResponseMessage response = await TranslatorClient().GetAsync(SameSourceTextUri(row.Id));

        // Assert
        SameSourceTextTranslationsResponse body =
            (await response.Content.ReadFromJsonAsync<SameSourceTextTranslationsResponse>(JsonOptions))!;
        body.TotalCount.ShouldBe(2);
        body.HasConflictingTranslations.ShouldBeFalse();
        body.Items.Select(item => item.TranslatedText).ShouldBe(["Topór wojenny", null]);
        body.Items.Last().Status.ShouldBe(TranslationStatus.Untranslated);
    }

    [Theory]
    [InlineData("topór wojenny")]
    [InlineData("Topór wojenny ")]
    public async Task Get_WhenTheTwinsPolishDiffersOnlyInCaseOrATrailingSpace_ShouldWarn(string twinPolish)
    {
        // Arrange: Polish is compared exactly, as the game file would differ too.
        Translation row = Row(1, SourceText, "Topór wojenny");
        await SeedAsync(row, Row(2, SourceText, twinPolish));

        // Act
        HttpResponseMessage response = await TranslatorClient().GetAsync(SameSourceTextUri(row.Id));

        // Assert
        SameSourceTextTranslationsResponse body =
            (await response.Content.ReadFromJsonAsync<SameSourceTextTranslationsResponse>(JsonOptions))!;
        body.TotalCount.ShouldBe(1);
        body.HasConflictingTranslations.ShouldBeTrue();
    }

    [Fact]
    public async Task Get_WhenTheEnglishDiffersOnlyInCase_ShouldNotCountItAsATwin()
    {
        // Arrange
        Translation row = Row(1, SourceText, "Topór wojenny");
        await SeedAsync(row, Row(2, SourceText.ToLowerInvariant(), "Krzepki Topornik"));

        // Act
        HttpResponseMessage response = await TranslatorClient().GetAsync(SameSourceTextUri(row.Id));

        // Assert
        SameSourceTextTranslationsResponse body =
            (await response.Content.ReadFromJsonAsync<SameSourceTextTranslationsResponse>(JsonOptions))!;
        body.TotalCount.ShouldBe(0);
        body.HasConflictingTranslations.ShouldBeFalse();
    }

    [Fact]
    public async Task Get_WhenTheDifferingTwinIsRemoved_ShouldLeaveItOut()
    {
        // Arrange
        Translation row = Row(1, SourceText, "Topór wojenny");
        await SeedAsync(row, Row(2, SourceText, "Krzepki Topornik", removed: true));

        // Act
        HttpResponseMessage response = await TranslatorClient().GetAsync(SameSourceTextUri(row.Id));

        // Assert
        SameSourceTextTranslationsResponse body =
            (await response.Content.ReadFromJsonAsync<SameSourceTextTranslationsResponse>(JsonOptions))!;
        body.TotalCount.ShouldBe(0);
        body.Items.ShouldBeEmpty();
        body.HasConflictingTranslations.ShouldBeFalse();
    }

    [Fact]
    public async Task Get_ShouldCountOnlyTheLiveTwinsWithTheSameArgsAndNoApprovedTranslationForTheFill()
    {
        // Arrange: three rows the fill can write, and one row of each kind it cannot (#1587, #1648). The draft
        // with this row's own text counts too: the panel cannot know what the translator will type.
        Translation row = Row(1, SourceText, "Topór wojenny");
        Translation approvedWithAWaitingCorrection = Row(6, SourceText, "Topór wojenny", approve: true);
        Translation needsReview = Row(7, "Sturdy Axeman, before", "Topór wojenny");
        await SeedAsync(
            row,
            Row(2, SourceText, polish: null),
            Row(3, SourceText, "Krzepki Topornik"),
            Row(4, SourceText, "Topór wojenny"),
            Row(5, SourceText, "Topór wojenny", approve: true),
            approvedWithAWaitingCorrection,
            needsReview,
            Row(8, SourceText, polish: null, removed: true),
            Row(9, SourceText, "Krzepki Topornik", removed: true),
            Row(10, SourceText, polish: null, argsOrder: "1", argsId: "1"),
            Row(11, SourceText, "Krzepki Topornik", argsOrder: "1", argsId: "1"));
        await ChangeRowAsync(approvedWithAWaitingCorrection.Id, async (dbContext, stored) =>
            await dbContext.SeedProposalAsync(stored, "Krzepki Topornik", _seederId, Now.AddMinutes(30)));
        await ChangeRowAsync(needsReview.Id, (_, stored) =>
        {
            stored.ApplySourceChange(TranslationSource.Create(SourceText, null, null).Value, _versionId, Now);
            return Task.CompletedTask;
        });

        // Act
        HttpResponseMessage response = await TranslatorClient().GetAsync(SameSourceTextUri(row.Id));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        SameSourceTextTranslationsResponse body =
            (await response.Content.ReadFromJsonAsync<SameSourceTextTranslationsResponse>(JsonOptions))!;
        body.FillableIdenticalCount.ShouldBe(3);
        body.FillableWithOtherTextCount.ShouldBe(2);
        body.TotalCount.ShouldBe(8);
    }

    [Fact]
    public async Task Get_FromAnApprovedRowWithAWaitingCorrection_ShouldCompareTheDraftsWithTheWaitingText()
    {
        // Arrange: the form shows the waiting text, so only the draft with the live text holds another one.
        Translation row = Row(1, SourceText, "Topór wojenny", approve: true);
        await SeedAsync(
            row,
            Row(2, SourceText, "Krzepki Topornik"),
            Row(3, SourceText, "Krzepki Topornik"),
            Row(4, SourceText, "Topór wojenny"));
        await ChangeRowAsync(row.Id, async (dbContext, stored) =>
            await dbContext.SeedProposalAsync(stored, "Krzepki Topornik", _seederId, Now.AddMinutes(30)));

        // Act
        SameSourceTextTranslationsResponse body = await GetWithLinksAsync(row.Id);

        // Assert
        body.FillableIdenticalCount.ShouldBe(3);
        body.FillableWithOtherTextCount.ShouldBe(1);
    }

    [Fact]
    public async Task Get_FromAnApprovedRowWithNothingWaiting_ShouldCompareTheDraftsWithTheLiveText()
    {
        // Arrange: the form shows the live text, so the draft with the same text holds no other one.
        Translation row = Row(1, SourceText, "Topór wojenny", approve: true);
        await SeedAsync(
            row,
            Row(2, SourceText, "Topór wojenny"),
            Row(3, SourceText, "Krzepki Topornik"));

        // Act
        SameSourceTextTranslationsResponse body = await GetWithLinksAsync(row.Id);

        // Assert
        body.FillableIdenticalCount.ShouldBe(2);
        body.FillableWithOtherTextCount.ShouldBe(1);
    }

    [Fact]
    public async Task Get_WhenEveryDraftHoldsThisRowsText_ShouldStillOfferTheFillAndCountNoOtherText()
    {
        // Arrange: the state right after a fill. The translator may type a new text next (#1648).
        Translation row = Row(1, SourceText, "Topór wojenny");
        await SeedAsync(row, Row(2, SourceText, "Topór wojenny"));

        // Act
        SameSourceTextTranslationsResponse body = await GetWithLinksAsync(row.Id);

        // Assert
        body.FillableIdenticalCount.ShouldBe(1);
        body.FillableWithOtherTextCount.ShouldBe(0);
        body.Links.ShouldHaveSingleItem().Rel.ShouldBe(Rels.FillIdentical);
    }

    [Fact]
    public async Task Get_WhenOnlyRowsTheFillNeverWritesHoldAnotherText_ShouldCountNoOtherText()
    {
        // Arrange: the one draft holds this row's text. An approved row and one in NeedsReview hold another
        // text, but the fill never writes them, so a copy of this row's text would change nothing (#1648).
        Translation row = Row(1, SourceText, "Topór wojenny");
        Translation needsReview = Row(4, "Stout-axe, before", "Krzepki Topornik");
        await SeedAsync(
            row,
            Row(2, SourceText, "Topór wojenny"),
            Row(3, SourceText, "Krzepki Topornik", approve: true),
            needsReview);
        await ChangeRowAsync(needsReview.Id, (_, stored) =>
        {
            stored.ApplySourceChange(TranslationSource.Create(SourceText, null, null).Value, _versionId, Now);
            return Task.CompletedTask;
        });

        // Act
        SameSourceTextTranslationsResponse body = await GetWithLinksAsync(row.Id);

        // Assert
        body.TotalCount.ShouldBe(3);
        body.FillableIdenticalCount.ShouldBe(1);
        body.FillableWithOtherTextCount.ShouldBe(0);
    }

    [Fact]
    public async Task Get_FromARowWithNoPolish_ShouldCountOnlyTheDraftsAsAnotherText()
    {
        // Arrange: an empty twin holds the same as this row, which is nothing.
        Translation row = Row(1, SourceText, polish: null);
        await SeedAsync(
            row,
            Row(2, SourceText, polish: null),
            Row(3, SourceText, polish: null),
            Row(4, SourceText, "Topór wojenny"));

        // Act
        SameSourceTextTranslationsResponse body = await GetWithLinksAsync(row.Id);

        // Assert
        body.FillableIdenticalCount.ShouldBe(3);
        body.FillableWithOtherTextCount.ShouldBe(1);
    }

    [Fact]
    public async Task Get_WithMoreEmptyTwinsThanAPage_ShouldCountThemAll()
    {
        // Arrange: the fill writes every empty twin, not only the 50 the panel lists (#1587).
        Translation row = Row(1, SourceText, "Topór wojenny");
        await SeedAsync([row, .. Enumerable.Range(2, 60).Select(gossipId => Row(gossipId, SourceText, polish: null))]);

        // Act
        HttpResponseMessage response = await TranslatorClient().GetAsync(SameSourceTextUri(row.Id));

        // Assert
        SameSourceTextTranslationsResponse body =
            (await response.Content.ReadFromJsonAsync<SameSourceTextTranslationsResponse>(JsonOptions))!;
        body.Items.Count.ShouldBe(ListSameSourceTextTranslations.MaxItems);
        body.FillableIdenticalCount.ShouldBe(60);
    }

    [Fact]
    public async Task Get_FromARowWithArgs_ShouldCountOnlyTheEmptyTwinsWithBothArgsEqual()
    {
        // Arrange
        Translation row = Row(1, SourceText, "Topór wojenny", argsOrder: "1-2", argsId: "1-2");
        await SeedAsync(
            row,
            Row(2, SourceText, polish: null, argsOrder: "1-2", argsId: "1-2"),
            Row(3, SourceText, polish: null, argsOrder: "1-2", argsId: null),
            Row(4, SourceText, polish: null, argsOrder: null, argsId: "1-2"),
            Row(5, SourceText, polish: null));

        // Act
        SameSourceTextTranslationsResponse body = await GetWithLinksAsync(row.Id);

        // Assert
        body.FillableIdenticalCount.ShouldBe(1);
        body.FillableWithOtherTextCount.ShouldBe(1);
        body.TotalCount.ShouldBe(4);
        body.Links.ShouldHaveSingleItem().Rel.ShouldBe(Rels.FillIdentical);
    }

    [Fact]
    public async Task Get_WithAnEmptyTwin_ShouldOfferTheFillLinkForThisRow()
    {
        // Arrange
        Translation row = Row(1, SourceText, "Topór wojenny");
        await SeedAsync(row, Row(2, SourceText, polish: null));

        // Act
        SameSourceTextTranslationsResponse body = await GetWithLinksAsync(row.Id);

        // Assert
        LinkDto fillLink = body.Links.ShouldHaveSingleItem();
        fillLink.Rel.ShouldBe(Rels.FillIdentical);
        fillLink.Method.ShouldBe("POST");
        fillLink.Href.ShouldEndWith($"/api/v1/translations/{row.Id.Value}/fill-identical");
    }

    [Fact]
    public async Task Get_WithOnlyADraftTwin_ShouldOfferTheFillLink()
    {
        // Arrange
        Translation row = Row(1, SourceText, "Topór wojenny");
        await SeedAsync(row, Row(2, SourceText, "Krzepki Topornik"));

        // Act
        SameSourceTextTranslationsResponse body = await GetWithLinksAsync(row.Id);

        // Assert
        body.FillableIdenticalCount.ShouldBe(1);
        body.Links.ShouldHaveSingleItem().Rel.ShouldBe(Rels.FillIdentical);
    }

    [Fact]
    public async Task Get_WithOnlyApprovedTwins_ShouldOfferNoFillLink()
    {
        // Arrange: an approved row is not a row the fill would write.
        Translation row = Row(1, SourceText, polish: null);
        await SeedAsync(row, Row(2, SourceText, "Topór wojenny", approve: true));

        // Act
        SameSourceTextTranslationsResponse body = await GetWithLinksAsync(row.Id);

        // Assert
        body.FillableIdenticalCount.ShouldBe(0);
        body.Links.ShouldBeEmpty();
    }

    [Fact]
    public async Task Get_WhenTheRowIsRemoved_ShouldReturn404()
    {
        // Arrange
        Translation removed = Row(1, SourceText, "Topór wojenny", removed: true);
        await SeedAsync(removed, Row(2, SourceText, "Krzepki Topornik"));

        // Act
        HttpResponseMessage response = await TranslatorClient().GetAsync(SameSourceTextUri(removed.Id));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Get_WhenTheRowHasNothingToTranslate_ShouldReturn404()
    {
        // Arrange: such a row is out of translation work, like a removed one (#1421).
        Translation row = Row(1, "..", polish: null);
        await SeedAsync(row, Row(2, "..", polish: null));

        // Act
        HttpResponseMessage response = await TranslatorClient().GetAsync(SameSourceTextUri(row.Id));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Get_WhenTheTwinsHaveNothingToTranslate_ShouldLeaveThemOutOfTheListTheNumbersAndTheFill()
    {
        // Arrange: a row with Polish keeps it when its English loses its last letter; the empty rows with that
        // English are out of translation work (#1421).
        Translation row = Row(1, SourceText, "Topór wojenny");
        Func<ApplicationWriteDbContext, Translation, Task> savePolish = _seedSteps[row.Id];
        _seedSteps[row.Id] = async (dbContext, seeded) =>
        {
            await savePolish(dbContext, seeded);
            seeded.ApplySourceChange(TranslationSource.Create("..", null, null).Value, _versionId, Now);
        };
        await SeedAsync(row, Row(2, "..", polish: null), Row(3, "..", polish: null));

        // Act
        SameSourceTextTranslationsResponse body = await GetWithLinksAsync(row.Id);

        // Assert
        body.Items.ShouldBeEmpty();
        body.TotalCount.ShouldBe(0);
        body.FillableIdenticalCount.ShouldBe(0);
        body.FillableWithOtherTextCount.ShouldBe(0);
        body.Links.ShouldBeEmpty();
    }

    [Fact]
    public async Task Get_WithUnknownId_ShouldReturn404()
    {
        // Act
        HttpResponseMessage response =
            await TranslatorClient().GetAsync($"/api/v1/translations/{Guid.NewGuid()}/same-source-text");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Get_WithoutToken_ShouldReturn401()
    {
        // Arrange
        Translation row = Row(1, SourceText, "Topór wojenny");
        await SeedAsync(row);

        // Act
        HttpResponseMessage response = await _factory.CreateClient().GetAsync(SameSourceTextUri(row.Id));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Unauthorized);
    }

    [Fact]
    public async Task Get_WithoutTheTranslatorRole_ShouldReturn403()
    {
        // Arrange
        Translation row = Row(1, SourceText, "Topór wojenny");
        await SeedAsync(row);
        HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TranslationSystemApiFactory.CreateAccessToken(role: "Reader"));

        // Act
        HttpResponseMessage response = await client.GetAsync(SameSourceTextUri(row.Id));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Forbidden);
    }

    public ListSameSourceTextTranslationsTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    private static string SameSourceTextUri(TranslationId id) =>
        $"/api/v1/translations/{id.Value}/same-source-text";

    private HttpClient TranslatorClient()
    {
        HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TranslationSystemApiFactory.CreateAccessToken(AuthConstants.Roles.Translator));
        return client;
    }

    private async Task<SameSourceTextTranslationsResponse> GetWithLinksAsync(TranslationId id)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, SameSourceTextUri(id));
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(MediaTypes.HateoasJson));
        HttpResponseMessage response = await TranslatorClient().SendAsync(request);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<SameSourceTextTranslationsResponse>(JsonOptions))!;
    }

    /// <summary>
    /// The rows first, then each row's proposal steps: a new row and its first proposal point at each other,
    /// so EF cannot insert both in one save.
    /// </summary>
    private async Task SeedAsync(params Translation[] rows)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        dbContext.Translations.AddRange(rows);
        await dbContext.SaveChangesAsync();

        foreach (Translation row in rows)
        {
            if (_seedSteps.Remove(row.Id, out Func<ApplicationWriteDbContext, Translation, Task>? steps))
            {
                await steps(dbContext, row);
                await dbContext.SaveChangesAsync();
            }
        }
    }

    private async Task ChangeRowAsync(TranslationId id, Func<ApplicationWriteDbContext, Translation, Task> change)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = await dbContext.Translations.SingleAsync(translation => translation.Id == id);
        await change(dbContext, row);
        await dbContext.SaveChangesAsync();
    }

    private Translation Row(
        long gossipId,
        string source,
        string? polish,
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

        _seedSteps[row.Id] = async (dbContext, seeded) =>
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
        };

        return row;
    }
}

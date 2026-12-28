using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using LotroKoniecDev.SharedKernel.Authorization;
using LotroKoniecDev.SharedKernel.StronglyTypedIds;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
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
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.Translations;

/// <summary>
/// A save names the text its page showed, in <c>If-Match</c> (#1589). Each test takes the tag from an answer of
/// the API, as a page does, and changes the row before it saves.
/// </summary>
[Collection("TranslationApi")]
public sealed class StaleTextSaveTests : IAsyncLifetime
{
    private const int FileId = 620756992;
    private const string TranslationsRoute = "/api/v1/translations";
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 0, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    private readonly TranslationSystemApiFactory _factory;
    private GameVersionId _versionId;
    private TranslatorId _seederId;

    public async Task InitializeAsync()
    {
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
    public async Task Save_WithTheTagThePageShowed_ShouldReplaceTheText()
    {
        // Arrange
        TranslationId id = await SeedAsync("Pierwszy");
        using HttpClient client = ClientFor(AuthConstants.Roles.Translator);
        TranslationDetailResponse page = await ReadAsync(client, id);

        // Act
        HttpResponseMessage response = await client.SaveTranslatedTextAsync(id, "Drugi", page.TranslatedTextETag);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ReadAsync(client, id)).WaitingProposal.ShouldNotBeNull().Text.ShouldBe("Drugi");
    }

    [Fact]
    public async Task Save_AfterSomeoneElseSaved_ShouldReturn412ChangeNothingAndSpendNoPermit()
    {
        // Arrange
        TranslationId id = await SeedAsync("Pierwszy");
        using HttpClient client = ClientFor(AuthConstants.Roles.Translator);
        using HttpClient otherPerson = ClientFor(AuthConstants.Roles.Reviewer);
        TranslationDetailResponse page = await ReadAsync(client, id);
        await SaveOkAsync(otherPerson, id, "Cudzy", page.TranslatedTextETag);

        // Act
        HttpResponseMessage response = await client.SaveTranslatedTextAsync(id, "Mój", page.TranslatedTextETag);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.PreconditionFailed);
        (await ReadErrorCodeAsync(response)).ShouldBe("Translations.StaleText");
        (await ReadAsync(client, id)).WaitingProposal.ShouldNotBeNull().Text.ShouldBe("Cudzy");
        (await ReadPermitsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task Save_IntoAnEmptyRowSomeoneJustFilled_ShouldReturn412AndKeepTheFirstText()
    {
        // Arrange
        TranslationId id = await SeedAsync(polish: null);
        using HttpClient client = ClientFor(AuthConstants.Roles.Translator);
        TranslationDetailResponse page = await ReadAsync(client, id);
        await SaveOkAsync(ClientFor(AuthConstants.Roles.Translator), id, "Pierwszy", page.TranslatedTextETag);

        // Act
        HttpResponseMessage response = await client.SaveTranslatedTextAsync(id, "Drugi", page.TranslatedTextETag);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.PreconditionFailed);
        (await ReadAsync(client, id)).TranslatedText.ShouldBe("Pierwszy");
    }

    [Fact]
    public async Task Save_AgainWithTheCurrentTagAfterARefusal_ShouldSaveAndCountAsAnOverwrite()
    {
        // Arrange: the page showed an empty row, so only the refusal makes this save an overwrite (ADR-0072).
        TranslationId id = await SeedAsync(polish: null);
        using HttpClient client = ClientFor(AuthConstants.Roles.Translator);
        TranslationDetailResponse page = await ReadAsync(client, id);
        await SaveOkAsync(ClientFor(AuthConstants.Roles.Reviewer), id, "Cudzy", page.TranslatedTextETag);
        HttpResponseMessage refused = await client.SaveTranslatedTextAsync(id, "Mój", page.TranslatedTextETag);
        TranslationDetailResponse current = await ReadAsync(client, id);

        // Act
        HttpResponseMessage response = await client.SaveTranslatedTextAsync(id, "Mój", current.TranslatedTextETag);

        // Assert
        refused.StatusCode.ShouldBe(HttpStatusCode.PreconditionFailed);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ReadAsync(client, id)).TranslatedText.ShouldBe("Mój");
        (await ReadPermitsAsync()).ShouldBe([true]);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("*")]
    [InlineData("none")]
    public async Task Save_WithNoReadableTag_ShouldReturn428AndChangeNothing(string? ifMatch)
    {
        // Arrange
        TranslationId id = await SeedAsync(polish: null);
        using HttpClient client = ClientFor(AuthConstants.Roles.Translator);

        // Act
        HttpResponseMessage response = await client.SaveTranslatedTextAsync(id, "Polski", ifMatch);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.PreconditionRequired);
        (await ReadErrorCodeAsync(response)).ShouldBe("Translations.TextTagRequired");
        (await ReadAsync(client, id)).TranslatedText.ShouldBeNull();
        (await ReadPermitsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task Save_WithAWeakTagOfTheShownText_ShouldReturn412()
    {
        // Arrange: If-Match compares strongly (RFC 9110 §13.1.1).
        TranslationId id = await SeedAsync("Pierwszy");
        using HttpClient client = ClientFor(AuthConstants.Roles.Translator);
        TranslationDetailResponse page = await ReadAsync(client, id);

        // Act
        HttpResponseMessage response = await client.SaveTranslatedTextAsync(id, "Drugi", $"W/{page.TranslatedTextETag}");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.PreconditionFailed);
    }

    [Fact]
    public async Task Save_OfTheTextTheRowShowsByNow_ShouldReturn200AndChangeNothing()
    {
        // Arrange: a retry after a lost answer, or two people who typed the same text.
        TranslationId id = await SeedAsync("Pierwszy");
        using HttpClient client = ClientFor(AuthConstants.Roles.Translator);
        TranslationDetailResponse page = await ReadAsync(client, id);
        await SaveOkAsync(ClientFor(AuthConstants.Roles.Reviewer), id, "Ten sam", page.TranslatedTextETag);
        TranslationDetailResponse before = await ReadAsync(client, id);

        // Act
        HttpResponseMessage response = await client.SaveTranslatedTextAsync(id, "Ten sam", page.TranslatedTextETag);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        TranslationDetailResponse answer = (await response.Content.ReadFromJsonAsync<TranslationDetailResponse>(JsonOptions))!;
        answer.WaitingProposal.ShouldBe(before.WaitingProposal);
        answer.UpdatedAt.ShouldBe(before.UpdatedAt);
        (await ReadPermitsAsync()).ShouldBeEmpty();
    }

    [Fact]
    public async Task Save_AfterAnApprovalOfTheShownText_ShouldNotBeRefused()
    {
        // Arrange: the approval moves the row's last change and its live text, but not the text it shows.
        TranslationId id = await SeedAsync("Czeka");
        using HttpClient client = ClientFor(AuthConstants.Roles.Translator);
        TranslationDetailResponse page = await ReadAsync(client, id);
        await ApproveAsync(id, page.WaitingProposal.ShouldNotBeNull().Id, page.UpdatedAt);

        // Act
        HttpResponseMessage response = await client.SaveTranslatedTextAsync(id, "Poprawka", page.TranslatedTextETag);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        TranslationDetailResponse row = await ReadAsync(client, id);
        row.LiveProposal.ShouldNotBeNull().Text.ShouldBe("Czeka");
        row.WaitingProposal.ShouldNotBeNull().Text.ShouldBe("Poprawka");
    }

    [Fact]
    public async Task Save_AfterAnImportAndAnApprovalAgain_ShouldNotBeRefused()
    {
        // Arrange: the import changes the English and the status, and the approval again makes a new proposal
        // with the same text.
        TranslationId id = await SeedAsync("W grze", approved: true);
        using HttpClient client = ClientFor(AuthConstants.Roles.Translator);
        TranslationDetailResponse page = await ReadAsync(client, id);
        await ChangeTheEnglishAsync(id, "New English");
        TranslationDetailResponse imported = await ReadAsync(client, id);
        await ApproveAsync(id, imported.LiveProposal.ShouldNotBeNull().Id, imported.UpdatedAt);

        // Act
        HttpResponseMessage response = await client.SaveTranslatedTextAsync(id, "Poprawka", page.TranslatedTextETag);

        // Assert
        imported.Status.ShouldBe(TranslationStatus.NeedsReview);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Czeka")]
    public async Task TheTag_ShouldBeTheSameInTheListTheDetailAndTheAnswerToASave(string? polish)
    {
        // Arrange
        TranslationId id = await SeedAsync(polish);
        using HttpClient client = ClientFor(AuthConstants.Roles.Translator);

        // Act
        string inTheDetail = (await ReadAsync(client, id)).TranslatedTextETag;
        string inTheList = await ReadListTagAsync(client);
        string inTheVisitorsList = await ReadListTagAsync(_factory.CreateClient());
        HttpResponseMessage saved = await client.SaveTranslatedTextAsync(id, "Nowy", inTheList);
        TranslationDetailResponse answer = (await saved.Content.ReadFromJsonAsync<TranslationDetailResponse>(JsonOptions))!;

        // Assert
        inTheList.ShouldBe(inTheDetail);
        inTheVisitorsList.ShouldBe(inTheDetail);
        saved.StatusCode.ShouldBe(HttpStatusCode.OK);
        answer.TranslatedTextETag.ShouldNotBe(inTheDetail);
        answer.TranslatedTextETag.ShouldBe((await ReadAsync(client, id)).TranslatedTextETag);
        saved.Headers.ETag.ShouldBeNull();
    }

    [Fact]
    public async Task TheListTag_OnAnApprovedRowWithAChangeWaiting_ShouldBeOfTheWaitingText()
    {
        // Arrange: the list shows the text that waits, not the live one (spec 0014).
        TranslationId id = await SeedAsync("W grze", approved: true);
        using HttpClient client = ClientFor(AuthConstants.Roles.Translator);
        TranslationDetailResponse page = await ReadAsync(client, id);
        await SaveOkAsync(client, id, "Czeka", page.TranslatedTextETag);

        // Act
        HttpResponseMessage response = await client.SaveTranslatedTextAsync(id, "Nowszy", await ReadListTagAsync(client));

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ReadAsync(client, id)).WaitingProposal.ShouldNotBeNull().Text.ShouldBe("Nowszy");
    }

    [Fact]
    public async Task TheDetailTag_OnAnApprovedRowWithAChangeWaiting_ShouldBeOfTheWaitingText()
    {
        // Arrange: the editor shows the text that waits too, so its tag has to let the next save through.
        TranslationId id = await SeedAsync("W grze", approved: true);
        using HttpClient client = ClientFor(AuthConstants.Roles.Translator);
        await SaveOkAsync(client, id, "Czeka", (await ReadAsync(client, id)).TranslatedTextETag);
        TranslationDetailResponse page = await ReadAsync(client, id);

        // Act
        HttpResponseMessage response = await client.SaveTranslatedTextAsync(id, "Nowszy", page.TranslatedTextETag);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await ReadAsync(client, id)).WaitingProposal.ShouldNotBeNull().Text.ShouldBe("Nowszy");
    }

    [Theory]
    [InlineData("PUT", "api/v1/translations/{id:guid}/translated-text")]
    [InlineData("POST", "api/v1/translations/{id:guid}/fill-identical")]
    public void TheEndpoint_ShouldDescribeTheHeaderItNeeds(string method, string path)
    {
        // Arrange: the API's own description is what a developer sends requests from.
        IApiDescriptionGroupCollectionProvider provider =
            _factory.Services.GetRequiredService<IApiDescriptionGroupCollectionProvider>();

        // Act
        ApiDescription endpoint = provider.ApiDescriptionGroups.Items
            .SelectMany(group => group.Items)
            .Single(description => description.HttpMethod == method && description.RelativePath == path);

        // Assert
        endpoint.ParameterDescriptions
            .Where(parameter => parameter.Source == BindingSource.Header)
            .Select(parameter => parameter.Name)
            .ShouldBe(["If-Match"]);
    }

    public StaleTextSaveTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    private static async Task<TranslationDetailResponse> ReadAsync(HttpClient client, TranslationId id) =>
        (await client.GetFromJsonAsync<TranslationDetailResponse>($"{TranslationsRoute}/{id.Value}", JsonOptions))!;

    private static async Task<string> ReadListTagAsync(HttpClient client) =>
        (await client.GetFromJsonAsync<PaginationResponse<TranslationListItemResponse>>(TranslationsRoute, JsonOptions))!
            .Items.Single().TranslatedTextETag;

    private static async Task SaveOkAsync(HttpClient client, TranslationId id, string text, string textTag) =>
        (await client.SaveTranslatedTextAsync(id, text, textTag)).EnsureSuccessStatusCode();

    private static async Task<string?> ReadErrorCodeAsync(HttpResponseMessage response)
    {
        await using Stream stream = await response.Content.ReadAsStreamAsync();
        using JsonDocument document = await JsonDocument.ParseAsync(stream);
        return document.RootElement.TryGetProperty("errorCode", out JsonElement code) ? code.GetString() : null;
    }

    private async Task ApproveAsync(TranslationId id, TranslationProposalId proposalId, DateTimeOffset seenUpdatedAt)
    {
        using HttpClient admin = ClientFor(AuthConstants.Roles.Admin);
        HttpResponseMessage response = await admin.PostAsJsonAsync(
            $"{TranslationsRoute}/{id.Value}/approve", new ApproveTranslationRequest(proposalId.Value, seenUpdatedAt));
        response.EnsureSuccessStatusCode();
    }

    /// <summary>What an import does to a row whose English changed.</summary>
    private async Task ChangeTheEnglishAsync(TranslationId id, string source)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = await dbContext.Translations.SingleAsync(translation => translation.Id == id);
        row.ApplySourceChange(TranslationSource.Create(source, null, null).Value, _versionId, Now.AddHours(1));
        await dbContext.SaveChangesAsync();
    }

    private async Task<TranslationId> SeedAsync(string? polish, bool approved = false)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = Translation.Create(
            FragmentKey.Create(FileId, 1).Value,
            TranslationSource.Create("English", null, null).Value,
            _versionId,
            Now).Value;

        if (polish is not null && approved)
        {
            await dbContext.SeedApprovedTextAsync(row, polish, _seederId, _seederId, Now);
        }
        else if (polish is not null)
        {
            await dbContext.SeedProposalAsync(row, polish, _seederId, Now);
        }

        await dbContext.SaveRowFirstAsync(row);
        return row.Id;
    }

    /// <summary>For each spent save permit, whether it replaced Polish.</summary>
    private async Task<List<bool>> ReadPermitsAsync()
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        return await dbContext.TranslationSaves.Select(translationSave => translationSave.ReplacedPolish).ToListAsync();
    }

    /// <summary>A plain translator spends the save budget; a reviewer, who is a translator too, does not.</summary>
    private HttpClient ClientFor(string role)
    {
        HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer",
            role == AuthConstants.Roles.Reviewer
                ? TranslationSystemApiFactory.CreateAccessTokenWithRoles(
                    Guid.NewGuid(), AuthConstants.Roles.Translator, AuthConstants.Roles.Reviewer)
                : TranslationSystemApiFactory.CreateAccessToken(role, AuthConstants.Scopes.Api, Guid.NewGuid()));
        return client;
    }
}

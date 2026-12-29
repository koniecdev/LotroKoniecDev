using System.Net.Http.Headers;
using System.Text.Json;
using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Hateoas;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.CatalogEntryAggregate.Enums;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.CatalogEntries;

[Collection("TranslationApi")]
public sealed class ListCatalogCategoriesTests : IAsyncLifetime
{
    private const string Route = "/api/v1/catalog-entries/categories";
    private const int FirstDid = 1879048192;
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly TranslationSystemApiFactory _factory;

    public async Task InitializeAsync()
    {
        await _factory.ResetDatabaseAsync(
            "TRUNCATE translation.\"Translations\", translation.\"GameVersions\", translation.\"Translators\" CASCADE;");

        (CatalogKind Kind, string? Category)[] entries =
        [
            (CatalogKind.Quest, "Shire"),
            (CatalogKind.Quest, "Bree-land"),
            (CatalogKind.Quest, null),
            (CatalogKind.Quest, "Shire"),
            (CatalogKind.Quest, "Angmar"),
            (CatalogKind.Deed, "Lore"),
            (CatalogKind.Deed, "Explorer")
        ];
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        foreach ((int index, (CatalogKind kind, string? category)) in entries.Index())
        {
            await dbContext.SeedCatalogEntryAsync(
                kind, FirstDid + index, "The Bird and Baby", [("Name", null, 620756992, 1)], category);
        }
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Theory]
    [InlineData("", new[] { "Angmar", "Bree-land", "Shire" })]
    [InlineData("?kind=%20", new[] { "Angmar", "Bree-land", "Shire" })]
    [InlineData("?kind=quest", new[] { "Angmar", "Bree-land", "Shire" })]
    [InlineData("?kind=DEED%00", new[] { "Explorer", "Lore" })]
    [InlineData("?kind=NoSuchKind", new string[0])]
    public async Task List_WithAKind_ShouldNameEachCategoryOfThatKindOnceInOrder(string options, string[] expectedCategories)
    {
        // Act
        CollectionResponse<string> categories =
            (await _factory.TranslatorClient().GetFromJsonAsync<CollectionResponse<string>>($"{Route}{options}", JsonOptions))
            .ShouldNotBeNull();

        // Assert
        categories.Items.ShouldBe(expectedCategories);
    }

    [Theory]
    [InlineData("", "")]
    [InlineData("?kind=deed", "?kind=deed")]
    public async Task List_AsHypermedia_ShouldCarryItsOwnAddress(string options, string expectedOptions)
    {
        // Arrange
        using HttpRequestMessage request = new(HttpMethod.Get, $"{Route}{options}");
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(MediaTypes.HateoasJson));

        // Act
        using HttpResponseMessage response = await _factory.TranslatorClient().SendAsync(request);
        CollectionResponse<string> categories =
            (await response.Content.ReadFromJsonAsync<CollectionResponse<string>>(JsonOptions)).ShouldNotBeNull();

        // Assert
        LinkDto self = categories.Links.ShouldHaveSingleItem();
        self.Rel.ShouldBe(Rels.Self);
        new Uri(self.Href).PathAndQuery.ShouldBe($"{Route}{expectedOptions}");
    }

    [Theory]
    [InlineData("none", HttpStatusCode.Unauthorized)]
    [InlineData("service", HttpStatusCode.Forbidden)]
    [InlineData("translator", HttpStatusCode.OK)]
    public async Task List_AsAnyCaller_ShouldAnswerOnlySignedInPeople(string callerKind, HttpStatusCode expectedStatus)
    {
        // Arrange: a refused caller must not wake the database (#1955).
        using HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = callerKind switch
        {
            "none" => null,
            "service" => new AuthenticationHeaderValue("Bearer", TranslationSystemApiFactory.CreateServiceAccessToken()),
            "translator" => new AuthenticationHeaderValue("Bearer", TranslationSystemApiFactory.CreateAccessToken()),
            _ => throw new ArgumentOutOfRangeException(nameof(callerKind), callerKind, null)
        };
        _factory.ReadContextSqlRecorder.Clear();
        _factory.WriteContextSqlRecorder.Clear();

        // Act
        HttpResponseMessage response = await client.GetAsync(Route);

        // Assert
        response.StatusCode.ShouldBe(expectedStatus);
        _factory.ReadContextSqlRecorder.Commands.Concat(_factory.WriteContextSqlRecorder.Commands).Any()
            .ShouldBe(expectedStatus is HttpStatusCode.OK);
    }

    public ListCatalogCategoriesTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }
}

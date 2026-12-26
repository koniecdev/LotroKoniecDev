using LotroKoniecDev.TranslationSystem.Contracts.Glossary;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate.Enums;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.Glossary;

/// <summary>
/// The database connection breaks at the commit of a glossary write. The write must neither fail when its
/// commit landed nor report success when it did not.
/// </summary>
[Collection("TranslationApi")]
public sealed class GlossaryLostCommitTests : IAsyncLifetime
{
    private readonly TranslationSystemApiFactory _factory;

    public Task InitializeAsync() => _factory.ResetDatabaseAsync(GlossaryCalls.TruncateSql);

    public Task DisposeAsync() => Task.CompletedTask;

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    public async Task Create_WhenTheConnectionBreaksAtTheCommit_ShouldAddTheTermOnce(bool afterTheCommit, int commits)
    {
        // Arrange
        LoseTheFirstCommit interceptor = new(afterTheCommit, WritesTheHistory);
        await using WebApplicationFactory<Program> host = _factory.WithWriteContextInterceptor(interceptor);
        using HttpClient client = host.ReviewerClient();

        // Act
        GlossaryEntryResponse entry = await client.AddTermAsync("Shirriff", "Szeryf");

        // Assert
        interceptor.Commits.ShouldBe(commits);
        (await client.GetTermsAsync()).Items.ShouldHaveSingleItem().Id.ShouldBe(entry.Id);
        (await client.GetChangesAsync()).Items.ShouldHaveSingleItem().Kind.ShouldBe(GlossaryChangeKind.Created);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    public async Task Update_WhenTheConnectionBreaksAtTheCommit_ShouldChangeTheTermOnce(bool afterTheCommit, int commits)
    {
        // Arrange
        GlossaryEntryResponse entry = await _factory.ReviewerClient().AddTermAsync("Shirriff", "Szeryf");
        LoseTheFirstCommit interceptor = new(afterTheCommit, WritesTheHistory);
        await using WebApplicationFactory<Program> host = _factory.WithWriteContextInterceptor(interceptor);
        using HttpClient client = host.ReviewerClient();

        // Act
        HttpResponseMessage response =
            await client.PutAsJsonAsync(GlossaryCalls.RouteOf(entry.Id), entry.WithPolish("Pogranicznik"));

        // Assert
        interceptor.Commits.ShouldBe(commits);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await client.GetTermsAsync()).Items.ShouldHaveSingleItem().PolishTerm.ShouldBe("Pogranicznik");
        (await client.GetChangesAsync()).Items.Select(change => change.Kind)
            .ShouldBe([GlossaryChangeKind.Changed, GlossaryChangeKind.Created]);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    public async Task Remove_WhenTheConnectionBreaksAtTheCommit_ShouldRemoveTheTermOnce(bool afterTheCommit, int commits)
    {
        // Arrange
        GlossaryEntryResponse entry = await _factory.ReviewerClient().AddTermAsync("Shirriff", "Szeryf");
        LoseTheFirstCommit interceptor = new(afterTheCommit, WritesTheHistory);
        await using WebApplicationFactory<Program> host = _factory.WithWriteContextInterceptor(interceptor);
        using HttpClient client = host.ReviewerClient();

        // Act
        HttpResponseMessage response = await client.DeleteAsync(GlossaryCalls.RouteOf(entry.Id));

        // Assert
        interceptor.Commits.ShouldBe(commits);
        response.StatusCode.ShouldBe(HttpStatusCode.NoContent);
        (await client.GetTermsAsync()).Items.ShouldBeEmpty();
        (await client.GetChangesAsync()).Items.Select(change => change.Kind)
            .ShouldBe([GlossaryChangeKind.Removed, GlossaryChangeKind.Created]);
    }

    [Theory]
    [InlineData(true, 1)]
    [InlineData(false, 2)]
    public async Task Import_WhenTheConnectionBreaksAtTheCommit_ShouldAddEveryTermOnce(bool afterTheCommit, int commits)
    {
        // Arrange
        LoseTheFirstCommit interceptor = new(afterTheCommit, WritesTheHistory);
        await using WebApplicationFactory<Program> host = _factory.WithWriteContextInterceptor(interceptor);
        using HttpClient client = host.AdminClient();
        ImportGlossaryEntriesRequest request = new(
        [
            new CreateGlossaryEntryRequest("Shirriff", "Szeryf"),
            new CreateGlossaryEntryRequest("Bree", "Bree")
        ]);

        // Act
        HttpResponseMessage response = await client.PostAsJsonAsync(GlossaryCalls.ImportRoute, request);

        // Assert
        interceptor.Commits.ShouldBe(commits);
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        (await response.Content.ReadFromJsonAsync<ImportGlossaryEntriesResponse>(GlossaryCalls.JsonOptions))
            .ShouldBe(new ImportGlossaryEntriesResponse(Added: 2, AlreadyPresent: 0));
        (await client.GetTermsAsync()).TotalCount.ShouldBe(2);
        (await client.GetChangesAsync()).TotalCount.ShouldBe(2);
    }

    public GlossaryLostCommitTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    // Every glossary write adds a history row, and it is still Added at the commit.
    private static bool WritesTheHistory(DbContext context) =>
        context.ChangeTracker.Entries<GlossaryChange>().Any(entry => entry.State == EntityState.Added);
}

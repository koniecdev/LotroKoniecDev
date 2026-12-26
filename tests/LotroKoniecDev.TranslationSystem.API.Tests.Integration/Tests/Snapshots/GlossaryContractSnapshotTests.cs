using LotroKoniecDev.SharedKernel.StronglyTypedIds;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.Snapshots;

/// <summary>
/// Pins the whole shape of the glossary's two read endpoints (#571). Who gets which link is asserted in
/// <c>GlossaryHateoasTests</c>.
/// </summary>
[Collection("TranslationApi")]
public sealed class GlossaryContractSnapshotTests : IAsyncLifetime
{
    private static readonly DateTimeOffset Now = new(2026, 12, 26, 0, 0, 0, TimeSpan.Zero);

    private readonly TranslationSystemApiFactory _factory;

    public async Task InitializeAsync()
    {
        await _factory.ResetDatabaseAsync(GlossaryCalls.TruncateSql);

        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translator author = Translator.Create(
            IdentityId.Create(), DisplayName.Create("Seed Author").Value, email: null, Now).Value;
        dbContext.Translators.Add(author);

        // One entry with every part and one with only the terms, which was changed once.
        dbContext.GlossaryEntries.Add(GlossaryEntry.Create(
            GlossaryEntryText.Create("Auctioneer", "Licytator", "zawód", ["Licytatorka"], warnsWhenMissing: false).Value,
            author.Id,
            Now));
        GlossaryEntry shirriff = GlossaryEntry.Create(
            GlossaryEntryText.Create("Shirriff", "Stróż", null, [], warnsWhenMissing: true).Value, author.Id, Now.AddDays(1));
        dbContext.GlossaryEntries.Add(shirriff);
        await dbContext.SaveChangesAsync();

        shirriff.Change(
            GlossaryEntryText.Create("Shirriff", "Szeryf", null, [], warnsWhenMissing: true).Value,
            author.Id,
            shirriff.LatestChangeId,
            Now.AddDays(2));
        await dbContext.SaveChangesAsync();
    }

    public Task DisposeAsync() => Task.CompletedTask;

    [Fact]
    public async Task ListGlossaryEntries_AsAdmin_MatchesTheHateoasContract()
    {
        using HttpClient client = _factory.AdminClient();

        using HttpResponseMessage response = await ApiSnapshot.GetHateoasAsync(client, GlossaryCalls.Route);
        string body = await ApiSnapshot.IndentAsync(response);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        await ApiSnapshot.ShouldServeUnescapedUtf8Async(response, "zawód");
        await Verifier.Verify(body, "json");
    }

    [Fact]
    public async Task ListGlossaryChanges_AsAdmin_MatchesTheHateoasContract()
    {
        using HttpClient client = _factory.AdminClient();

        using HttpResponseMessage response = await ApiSnapshot.GetHateoasAsync(client, GlossaryCalls.ChangesRoute);
        string body = await ApiSnapshot.IndentAsync(response);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        await ApiSnapshot.ShouldServeUnescapedUtf8Async(response, "Stróż");
        await Verifier.Verify(body, "json");
    }

    public GlossaryContractSnapshotTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }
}

using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration;

/// <summary>
/// The save's address names the row by its id (#1588), while most tests seed rows by their game key.
/// </summary>
internal static class TranslatedTextSaving
{
    public static string RouteFor(TranslationId id) => $"/api/v1/translations/{id.Value}/translated-text";

    public static async Task<TranslationId> TranslationIdOfAsync(
        this WebApplicationFactory<Program> host,
        int fileId,
        long gossipId)
    {
        using IServiceScope scope = host.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();

        return await dbContext.Translations
            .AsNoTracking()
            .Where(translation => translation.FragmentKey.FileId == fileId && translation.FragmentKey.GossipId == gossipId)
            .Select(translation => translation.Id)
            .SingleAsync();
    }

    /// <summary>Looks the row up by its game key, then saves its text at the row's own address.</summary>
    public static async Task<HttpResponseMessage> SaveTranslatedTextAsync(
        this HttpClient client,
        WebApplicationFactory<Program> host,
        int fileId,
        long gossipId,
        string translatedText)
    {
        TranslationId id = await host.TranslationIdOfAsync(fileId, gossipId);

        return await client.PutAsJsonAsync(RouteFor(id), new SaveTranslatedTextRequest(translatedText));
    }
}

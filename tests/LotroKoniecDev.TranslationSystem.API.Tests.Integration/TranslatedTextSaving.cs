using System.Net.Http.Json;
using LotroKoniecDev.TranslationSystem.API.Features.Translations;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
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

    /// <summary>
    /// The tag a page that shows the row as it is now would send (#1589). It is read from the database, so a test
    /// makes no request it does not show.
    /// </summary>
    /// <returns><c>null</c> when there is no such row.</returns>
    public static async Task<string?> ShownTextTagAsync(this WebApplicationFactory<Program> host, TranslationId id)
    {
        using IServiceScope scope = host.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation? row = await dbContext.Translations
            .AsNoTracking()
            .SingleOrDefaultAsync(translation => translation.Id == id);

        return row is null ? null : TranslatedTextETag.Of(row.ShownText);
    }

    /// <summary>The header goes out as given, so a test can send one the API cannot read; <c>null</c> sends none.</summary>
    public static async Task<HttpResponseMessage> SendWithTextTagAsync(
        this HttpClient client,
        HttpMethod method,
        string route,
        object body,
        string? textTag)
    {
        using HttpRequestMessage request = new(method, route) { Content = JsonContent.Create(body, body.GetType()) };
        if (textTag is not null && !request.Headers.TryAddWithoutValidation("If-Match", textTag))
        {
            throw new InvalidOperationException($"The test's If-Match value cannot be sent: {textTag}");
        }

        return await client.SendAsync(request);
    }

    public static Task<HttpResponseMessage> SaveTranslatedTextAsync(
        this HttpClient client,
        TranslationId id,
        string translatedText,
        string? textTag) =>
        client.SendWithTextTagAsync(HttpMethod.Put, RouteFor(id), new SaveTranslatedTextRequest(translatedText), textTag);

    /// <summary>
    /// Looks the row up by its game key, then saves its text at the row's own address, from a page that shows the
    /// row as it is now.
    /// </summary>
    public static async Task<HttpResponseMessage> SaveTranslatedTextAsync(
        this HttpClient client,
        WebApplicationFactory<Program> host,
        int fileId,
        long gossipId,
        string translatedText)
    {
        TranslationId id = await host.TranslationIdOfAsync(fileId, gossipId);

        return await client.SaveTranslatedTextAsync(id, translatedText, await host.ShownTextTagAsync(id));
    }
}

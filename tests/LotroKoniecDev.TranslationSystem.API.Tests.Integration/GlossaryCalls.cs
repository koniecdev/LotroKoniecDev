using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.Json.Serialization;
using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.SharedKernel.Authorization;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.Glossary;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;
using Microsoft.AspNetCore.Mvc.Testing;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration;

/// <summary>
/// The glossary endpoints' addresses and the callers their tests need.
/// </summary>
internal static class GlossaryCalls
{
    public const string Route = "/api/v1/glossary";
    public const string ChangesRoute = "/api/v1/glossary/changes";
    public const string ImportRoute = "/api/v1/glossary/import";

    /// <summary>
    /// The entries are named here because no other table empties them. The cascade takes the history with them.
    /// </summary>
    public const string TruncateSql =
        "TRUNCATE translation.\"Translations\", translation.\"GameVersions\", translation.\"Translators\", translation.\"GlossaryEntries\" CASCADE;";

    public static readonly JsonSerializerOptions JsonOptions =
        new(JsonSerializerDefaults.Web) { Converters = { new JsonStringEnumConverter() } };

    public static HttpClient ClientAs(this WebApplicationFactory<Program> factory, params string[] roles)
    {
        HttpClient client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TranslationSystemApiFactory.CreateAccessTokenWithRoles(Guid.NewGuid(), roles));
        return client;
    }

    /// <summary>A Reviewer always keeps Translator (#1488).</summary>
    public static HttpClient ReviewerClient(this WebApplicationFactory<Program> factory) =>
        factory.ClientAs(AuthConstants.Roles.Translator, AuthConstants.Roles.Reviewer);

    public static HttpClient TranslatorClient(this WebApplicationFactory<Program> factory) =>
        factory.ClientAs(AuthConstants.Roles.Translator);

    public static HttpClient AdminClient(this WebApplicationFactory<Program> factory) =>
        factory.ClientAs(AuthConstants.Roles.Admin);

    public static async Task<GlossaryEntryResponse> AddTermAsync(
        this HttpClient client,
        string englishTerm,
        string polishTerm,
        string? note = null,
        string[]? otherPolishForms = null,
        bool warnsWhenMissing = true)
    {
        HttpResponseMessage response = await client.PostAsJsonAsync(
            Route, new CreateGlossaryEntryRequest(englishTerm, polishTerm, note, otherPolishForms, warnsWhenMissing));

        response.StatusCode.ShouldBe(HttpStatusCode.Created, await response.Content.ReadAsStringAsync());
        return (await response.Content.ReadFromJsonAsync<GlossaryEntryResponse>(JsonOptions))!;
    }

    public static UpdateGlossaryEntryRequest WithPolish(this GlossaryEntryResponse entry, string polishTerm) =>
        new(entry.EnglishTerm, polishTerm, entry.Note, entry.OtherPolishForms, entry.WarnsWhenMissing, entry.Version);

    public static string RouteOf(GlossaryEntryId id) => $"{Route}/{id.Value}";

    public static async Task<PaginationResponse<GlossaryEntryResponse>> GetTermsAsync(this HttpClient client, string query = "") =>
        (await client.GetFromJsonAsync<PaginationResponse<GlossaryEntryResponse>>(Route + query, JsonOptions))!;

    public static async Task<PaginationResponse<GlossaryChangeResponse>> GetChangesAsync(this HttpClient client, string query = "") =>
        (await client.GetFromJsonAsync<PaginationResponse<GlossaryChangeResponse>>(ChangesRoute + query, JsonOptions))!;

    public static async Task<string?> ReadErrorCodeAsync(HttpResponseMessage response)
    {
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("errorCode").GetString();
    }

    public static async Task<string?> ReadDetailAsync(HttpResponseMessage response)
    {
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("detail").GetString();
    }

    public static async Task<T> GetWithLinksAsync<T>(this HttpClient client, string route)
    {
        using HttpRequestMessage request = new(HttpMethod.Get, route);
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue(MediaTypes.HateoasJson));
        HttpResponseMessage response = await client.SendAsync(request);

        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        return (await response.Content.ReadFromJsonAsync<T>(JsonOptions))!;
    }
}

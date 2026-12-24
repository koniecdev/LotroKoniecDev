using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using LotroKoniecDev.TranslationSystem.Contracts.GameVersions;
using LotroKoniecDev.TranslationSystem.Contracts.Import;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationAggregate;
using LotroKoniecDev.TranslationSystem.E2E.Tests.Extensions;

namespace LotroKoniecDev.TranslationSystem.E2E.Tests.Clients;

/// <summary>
/// Plain methods unwrap the typed response; the <c>Raw</c> variants return the
/// <see cref="HttpResponseMessage"/>, so tests can check status codes and headers.
/// </summary>
public sealed class TranslationSystemApiClient : IDisposable
{
    private const string TranslationsRoute = "/api/v1/translations";
    private const string GameVersionsRoute = "/api/v1/game-versions";

    private readonly HttpClient _client;
    private readonly JsonSerializerOptions _jsonOptions;

    public TranslationSystemApiClient(string baseUrl, JsonSerializerOptions jsonOptions, string? bearerToken)
    {
        _client = new HttpClient { BaseAddress = new Uri(baseUrl) };
        _jsonOptions = jsonOptions;

        if (!string.IsNullOrEmpty(bearerToken))
        {
            _client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", bearerToken);
        }
    }

    public async Task<GameVersionResponse> RegisterGameVersionAsync(string version)
    {
        HttpResponseMessage response = await _client.PostAsJsonAsync(
            GameVersionsRoute, new RegisterGameVersionRequest(version), _jsonOptions);
        string content = await response.EnsureSuccessWithDetailsAsync();
        return Deserialize<GameVersionResponse>(content);
    }

    public async Task<ImportSummary> ImportAsync(Guid gameVersionId, params string[] lines)
    {
        using ByteArrayContent fileContent = new(Encoding.UTF8.GetBytes(string.Join('\n', lines)));
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        using MultipartFormDataContent form = new() { { fileContent, "file", "exported.txt" } };

        HttpResponseMessage response = await _client.PostAsync(
            new Uri($"{GameVersionsRoute}/{gameVersionId}/import", UriKind.Relative), form);
        string content = await response.EnsureSuccessWithDetailsAsync();
        return Deserialize<ImportSummary>(content);
    }

    public async Task<PaginationResponse<TranslationListItemResponse>> ListTranslationsAsync()
    {
        HttpResponseMessage response = await _client.GetAsync(new Uri(TranslationsRoute, UriKind.Relative));
        string content = await response.EnsureSuccessWithDetailsAsync();
        return Deserialize<PaginationResponse<TranslationListItemResponse>>(content);
    }

    public async Task<HttpResponseMessage> ListTranslationsRawAsync() =>
        await _client.GetAsync(new Uri(TranslationsRoute, UriKind.Relative));

    public async Task<HttpResponseMessage> GetStatsRawAsync() =>
        await _client.GetAsync(new Uri($"{TranslationsRoute}/stats", UriKind.Relative));

    public async Task<TranslationDetailResponse> GetTranslationAsync(Guid id)
    {
        HttpResponseMessage response = await _client.GetAsync(new Uri($"{TranslationsRoute}/{id}", UriKind.Relative));
        string content = await response.EnsureSuccessWithDetailsAsync();
        return Deserialize<TranslationDetailResponse>(content);
    }

    /// <summary>
    /// Saves the text at the row's own text address (#1588), like a page that has just read the row: the save
    /// names the text it replaces (#1589).
    /// </summary>
    public async Task<TranslationDetailResponse> SaveTranslatedTextAsync(TranslationId id, string translatedText)
    {
        TranslationDetailResponse shown = await GetTranslationAsync(id.Value);
        using HttpRequestMessage request = new(
            HttpMethod.Put, new Uri($"{TranslationsRoute}/{id.Value}/translated-text", UriKind.Relative))
        {
            Content = JsonContent.Create(new SaveTranslatedTextRequest(translatedText), options: _jsonOptions)
        };
        request.Headers.IfMatch.Add(EntityTagHeaderValue.Parse(shown.TranslatedTextETag));
        HttpResponseMessage response = await _client.SendAsync(request);
        string content = await response.EnsureSuccessWithDetailsAsync();
        return Deserialize<TranslationDetailResponse>(content);
    }

    /// <summary>Approves the waiting proposal <paramref name="shown"/> carries, as the reviewer saw it (spec 0014).</summary>
    public async Task<HttpResponseMessage> ApproveRawAsync(TranslationDetailResponse shown)
    {
        TranslationProposalResponse waiting = shown.WaitingProposal
            ?? throw new InvalidOperationException($"Translation {shown.Id.Value} has no waiting proposal to approve.");

        return await _client.PostAsJsonAsync(
            new Uri($"{TranslationsRoute}/{shown.Id.Value}/approve", UriKind.Relative),
            new ApproveTranslationRequest(waiting.Id.Value, shown.UpdatedAt),
            _jsonOptions);
    }

    public async Task<HttpResponseMessage> DownloadFileRawAsync(string language, EntityTagHeaderValue? ifNoneMatch = null)
    {
        using HttpRequestMessage request = new(
            HttpMethod.Get, new Uri($"/api/v1/translation-files/{language}", UriKind.Relative));

        if (ifNoneMatch is not null)
        {
            request.Headers.IfNoneMatch.Add(ifNoneMatch);
        }

        return await _client.SendAsync(request);
    }

    private T Deserialize<T>(string content) =>
        JsonSerializer.Deserialize<T>(content, _jsonOptions)
        ?? throw new InvalidOperationException($"Null response deserializing {typeof(T).Name}.");

    public void Dispose() => _client.Dispose();
}

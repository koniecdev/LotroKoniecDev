using System.Globalization;
using System.Text.Json;
using LotroKoniecDev.Frontend.Infrastructure.Errors;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients;
using LotroKoniecDev.TranslationSystem.Contracts.Glossary;

namespace LotroKoniecDev.Frontend.Components.Pages.Glossary;

/// <summary>
/// Reads the file with the first agreed terms, a JSON list of <see cref="CreateGlossaryEntryRequest"/> (spec
/// 0024). A file that cannot be read gets a Polish sentence and nothing is sent; the API checks the terms.
/// </summary>
internal static class GlossaryFileReader
{
    /// <summary>The file of the first terms has 72 KB.</summary>
    internal const long MaxBytes = 512 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public static async Task<ApiResult<ImportGlossaryEntriesRequest>> ReadAsync(
        IFormFile? file,
        CancellationToken cancellationToken)
    {
        if (file is null || file.Length is 0)
        {
            return Failure("Wybierz plik z terminami.");
        }

        if (file.Length > MaxBytes)
        {
            return Failure("Plik jest za duży. Może mieć najwyżej 512 KB.");
        }

        try
        {
            await using Stream stream = file.OpenReadStream();
            List<CreateGlossaryEntryRequest?>? entries =
                await JsonSerializer.DeserializeAsync<List<CreateGlossaryEntryRequest?>>(stream, JsonOptions, cancellationToken);

            return entries switch
            {
                null => Unreadable(),
                [] => Failure("Plik nie ma żadnego terminu."),
                { Count: > ImportGlossaryEntriesRequest.MaxEntries } => Failure(string.Create(
                    CultureInfo.InvariantCulture,
                    $"Plik ma za dużo terminów. Może ich mieć najwyżej {ImportGlossaryEntriesRequest.MaxEntries}.")),
                _ when entries.Contains(null) => Unreadable(),
                _ => ApiResult.Success(new ImportGlossaryEntriesRequest([.. entries.OfType<CreateGlossaryEntryRequest>()]))
            };
        }
        catch (JsonException)
        {
            return Unreadable();
        }
    }

    private static ApiResult<ImportGlossaryEntriesRequest> Unreadable() =>
        Failure("Nie udało się odczytać pliku. Wybierz plik JSON z listą terminów.");

    private static ApiResult<ImportGlossaryEntriesRequest> Failure(string message) =>
        ApiResult.Failure<ImportGlossaryEntriesRequest>(ApiProblemCopy.FrontendAuthored(message));
}

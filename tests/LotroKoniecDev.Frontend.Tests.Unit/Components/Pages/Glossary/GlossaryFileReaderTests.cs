using System.Text;
using LotroKoniecDev.Frontend.Components.Pages.Glossary;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients;
using LotroKoniecDev.TranslationSystem.Contracts.Glossary;
using Microsoft.AspNetCore.Http;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.Glossary;

public sealed class GlossaryFileReaderTests
{
    private const string Term = """{ "englishTerm": "Shirriff", "polishTerm": "Szeryf" }""";
    private const string UnreadableMessage = "Nie udało się odczytać pliku. Wybierz plik JSON z listą terminów.";

    [Fact]
    public async Task ReadAsync_AListOfTerms_ShouldReadEveryField()
    {
        // Arrange
        IFormFile file = FileOf(
            """
            [
              { "englishTerm": "Auctioneer", "polishTerm": "Licytator", "note": "zawód", "otherPolishForms": ["Licytatorka"], "warnsWhenMissing": false },
              { "englishTerm": "Shirriff", "polishTerm": "Szeryf" }
            ]
            """);

        // Act
        ApiResult<ImportGlossaryEntriesRequest> result = await GlossaryFileReader.ReadAsync(file, CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        result.Value.Entries.Count.ShouldBe(2);
        CreateGlossaryEntryRequest full = result.Value.Entries[0];
        (full.EnglishTerm, full.PolishTerm, full.Note, full.WarnsWhenMissing).ShouldBe(("Auctioneer", "Licytator", "zawód", false));
        full.OtherPolishForms.ShouldBe(["Licytatorka"]);
        result.Value.Entries[1].ShouldBe(new CreateGlossaryEntryRequest("Shirriff", "Szeryf"));
    }

    [Theory]
    [InlineData("not json")]
    [InlineData("[{ \"englishTerm\": \"Shirriff\"")]
    [InlineData("{ \"englishTerm\": \"Shirriff\" }")]
    [InlineData("null")]
    [InlineData("[null]")]
    [InlineData("[1]")]
    public async Task ReadAsync_AFileThatIsNoListOfTerms_ShouldFailInPolish(string content)
    {
        // Act
        ApiResult<ImportGlossaryEntriesRequest> result =
            await GlossaryFileReader.ReadAsync(FileOf(content), CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.ProblemDetails!.Title.ShouldBe(UnreadableMessage);
    }

    [Fact]
    public async Task ReadAsync_NoFile_ShouldAskForOne()
    {
        // Act
        ApiResult<ImportGlossaryEntriesRequest> missing = await GlossaryFileReader.ReadAsync(null, CancellationToken.None);
        ApiResult<ImportGlossaryEntriesRequest> empty = await GlossaryFileReader.ReadAsync(FileOf(""), CancellationToken.None);

        // Assert
        missing.ProblemDetails!.Title.ShouldBe("Wybierz plik z terminami.");
        empty.ProblemDetails!.Title.ShouldBe("Wybierz plik z terminami.");
    }

    [Theory]
    [InlineData(512 * 1024, true)]
    [InlineData(512 * 1024 + 1, false)]
    public async Task ReadAsync_AtTheSizeLimit_ShouldTakeItAndRefuseOneMoreByte(int bytes, bool succeeds)
    {
        // Arrange: white space after the list, so the size does not depend on the terms.
        string content = $"[{Term}]".PadRight(bytes);

        // Act
        ApiResult<ImportGlossaryEntriesRequest> result =
            await GlossaryFileReader.ReadAsync(FileOf(content), CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBe(succeeds);
        (result.ProblemDetails?.Title).ShouldBe(succeeds ? null : "Plik jest za duży. Może mieć najwyżej 512 KB.");
    }

    [Theory]
    [InlineData(1000, true)]
    [InlineData(1001, false)]
    public async Task ReadAsync_AtTheLimitOfTerms_ShouldTakeItAndRefuseOneMore(int terms, bool succeeds)
    {
        // Act
        ApiResult<ImportGlossaryEntriesRequest> result = await GlossaryFileReader.ReadAsync(
            FileOf($"[{string.Join(',', Enumerable.Repeat(Term, terms))}]"), CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBe(succeeds);
        (result.ProblemDetails?.Title).ShouldBe(succeeds ? null : "Plik ma za dużo terminów. Może ich mieć najwyżej 1000.");
    }

    [Fact]
    public async Task ReadAsync_AnEmptyList_ShouldSayThatTheFileHasNoTerm()
    {
        // Act
        ApiResult<ImportGlossaryEntriesRequest> result =
            await GlossaryFileReader.ReadAsync(FileOf("[]"), CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue();
        result.ProblemDetails!.Title.ShouldBe("Plik nie ma żadnego terminu.");
    }

    private static FormFile FileOf(string content)
    {
        byte[] bytes = Encoding.UTF8.GetBytes(content);
        return new FormFile(new MemoryStream(bytes), 0, bytes.Length, "ImportInput.File", "terms.json");
    }
}

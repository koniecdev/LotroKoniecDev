using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Infrastructure.Storage;

namespace LotroKoniecDev.Infrastructure.Tests.Integration.Tests;

/// <summary>
/// The translation file and the two small files next to it, against the real filesystem: the ETag the
/// conditional request needs, and the endpoint the sync falls back to when the server is down (#611).
/// The two are read back the way the launch reads them: the fallback rests on the value surviving a round
/// trip and still parsing as a URI.
/// </summary>
public sealed class TranslationFileCacheTests : IDisposable
{
    private const string Content = "polish content";
    private const string ETag = "\"579BDE6E87308282DEA0FCB1A3E8AF668BF6F558CC4545457C696EFB75F7FD18\"";
    private const string EndpointHref = "https://tms.example.com/api/v1/translation-files/pl";

    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), $"lotro-cache-tests-{Guid.NewGuid():N}");

    private readonly TranslationFileCache _sut = new();

    private string TranslationFilePath => Path.Combine(_directory, "translations", "polish.txt");

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    [Fact]
    public void Save_OverAnEarlierFile_ShouldReplaceTheFileAndItsETagAndLeaveNothingElse()
    {
        // Arrange
        _sut.Save(TranslationFilePath, "an earlier, longer polish content", "\"earlier\"");

        // Act
        Result save = _sut.Save(TranslationFilePath, Content, ETag);

        // Assert
        save.IsSuccess.ShouldBeTrue();
        File.ReadAllText(TranslationFilePath).ShouldBe(Content);
        _sut.ReadETag(TranslationFilePath).ShouldBe(ETag);
        FilesInTheFolder().ShouldBe(["polish.txt", "polish.txt.etag"]);
    }

    [Fact]
    public void Save_ThatCannotWriteTheNewFile_ShouldFailAndKeepTheEarlierFileWithItsETag()
    {
        // Arrange: a folder in the place of the temporary file makes the write fail on every OS (#1383).
        _sut.Save(TranslationFilePath, Content, ETag);
        Directory.CreateDirectory(TranslationFilePath + ".tmp");

        // Act
        Result save = _sut.Save(TranslationFilePath, "a new polish content", "\"new\"");

        // Assert
        save.IsFailure.ShouldBeTrue();
        save.Error.Code.ShouldBe("TranslationFileSync.CacheWriteError");
        File.ReadAllText(TranslationFilePath).ShouldBe(Content);
        _sut.ReadETag(TranslationFilePath).ShouldBe(ETag);
    }

    [Fact]
    public void Save_ThatCannotWriteTheETag_ShouldFailAndKeepTheEarlierETag()
    {
        // Arrange: a folder in the place of the ETag's temporary file, so only the second step fails.
        _sut.Save(TranslationFilePath, Content, ETag);
        Directory.CreateDirectory(TranslationFilePath + ".etag.tmp");

        // Act
        Result save = _sut.Save(TranslationFilePath, "a new polish content", "\"new\"");

        // Assert: the old ETag next to the new file only makes the next run download it again.
        save.IsFailure.ShouldBeTrue();
        File.ReadAllText(TranslationFilePath).ShouldBe("a new polish content");
        _sut.ReadETag(TranslationFilePath).ShouldBe(ETag);
    }

    [Fact]
    public void Save_ThatCannotReplaceTheFile_ShouldFailAndLeaveNoTemporaryFile()
    {
        // Arrange: the new text is written, but a folder sits where the file must go.
        Directory.CreateDirectory(TranslationFilePath);

        // Act
        Result save = _sut.Save(TranslationFilePath, Content, ETag);

        // Assert: no ETag either, or the server would answer that the missing file is current.
        save.IsFailure.ShouldBeTrue();
        FilesInTheFolder().ShouldBeEmpty();
    }

    [Fact]
    public void ReadEndpointHref_WithNothingCached_ShouldReturnNull()
    {
        // Act: the first-ever run: the sidecar does not exist yet.
        string? href = _sut.ReadEndpointHref(TranslationFilePath);

        // Assert
        href.ShouldBeNull();
    }

    [Fact]
    public void SaveEndpointHref_ShouldRoundTripAValueThatStillParsesAsAnAbsoluteUri()
    {
        // Arrange: the resolver re-parses whatever comes back, so a round trip that mangles the
        // value (an added BOM, a stripped scheme) would silently disable the outage fallback.
        Result save = _sut.SaveEndpointHref(TranslationFilePath, EndpointHref);

        // Act
        string? href = _sut.ReadEndpointHref(TranslationFilePath);

        // Assert
        save.IsSuccess.ShouldBeTrue();
        href.ShouldBe(EndpointHref);
        Uri.TryCreate(href, UriKind.Absolute, out Uri? parsed).ShouldBeTrue();
        parsed!.ToString().ShouldBe(EndpointHref);
    }

    [Fact]
    public void SaveEndpointHref_ShouldCreateTheDirectoryAndNotDisturbTheTranslationFile()
    {
        // Arrange: the endpoint hint can be written on a 304, when no file is downloaded at all.
        _sut.Save(TranslationFilePath, Content, ETag);

        // Act
        Result save = _sut.SaveEndpointHref(TranslationFilePath, EndpointHref);

        // Assert
        save.IsSuccess.ShouldBeTrue();
        File.ReadAllText(TranslationFilePath).ShouldBe(Content);
        _sut.ReadETag(TranslationFilePath).ShouldBe(ETag);
        _sut.ReadEndpointHref(TranslationFilePath).ShouldBe(EndpointHref);
    }

    [Fact]
    public void SaveEndpointHref_ShouldOverwriteAPreviouslyCachedEndpoint()
    {
        // Arrange: the server legitimately moved the path behind the rel.
        _sut.SaveEndpointHref(TranslationFilePath, EndpointHref);

        // Act
        Result save = _sut.SaveEndpointHref(TranslationFilePath, "https://tms.example.com/downloads/pl.txt");

        // Assert
        save.IsSuccess.ShouldBeTrue();
        _sut.ReadEndpointHref(TranslationFilePath).ShouldBe("https://tms.example.com/downloads/pl.txt");
    }

    [Fact]
    public void ReadEndpointHref_WithABlankSidecar_ShouldReturnSomethingTheResolverTreatsAsNothingCached()
    {
        // Arrange: a truncated or interrupted write leaves an empty file behind, which must read as
        // "no endpoint cached" rather than as an endpoint that happens to be blank.
        Directory.CreateDirectory(Path.GetDirectoryName(TranslationFilePath)!);
        File.WriteAllText(TranslationFilePath + ".endpoint", "   ");

        // Act
        string? href = _sut.ReadEndpointHref(TranslationFilePath);

        // Assert
        string.IsNullOrWhiteSpace(href).ShouldBeTrue();
    }

    [Fact]
    public void ReadEndpointHref_WhenTheSidecarPathIsNotAReadableFile_ShouldDegradeToNothingCached()
    {
        // Arrange: the launch must never fail because of a broken cache entry. A directory where the
        // file should be is the portable way to get a path that exists but cannot be read. An ACL
        // that throws UnauthorizedAccessException cannot be produced on every platform, so it is not
        // asserted.
        Directory.CreateDirectory(TranslationFilePath + ".endpoint");

        // Act
        string? href = _sut.ReadEndpointHref(TranslationFilePath);

        // Assert
        href.ShouldBeNull();
    }

    private string?[] FilesInTheFolder() =>
        [.. Directory.GetFiles(Path.GetDirectoryName(TranslationFilePath)!).Select(Path.GetFileName).Order(StringComparer.Ordinal)];
}

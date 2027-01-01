using System.Collections.Concurrent;
using System.Diagnostics.Metrics;
using System.IO.Compression;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using LotroKoniecDev.Application.Features.TranslationFileSyncing;
using LotroKoniecDev.Application.Parsers;
using LotroKoniecDev.SharedKernel.Authorization;
using LotroKoniecDev.SharedKernel.StronglyTypedIds;
using LotroKoniecDev.TranslationSystem.API.Features.TranslationFiles;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GameVersionAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.DbContexts.WriteDbContexts;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GameVersionAggregate;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Integration.Tests.TranslationFiles;

[Collection("TranslationApi")]
public sealed class GetTranslationFileTests : IAsyncLifetime
{
    private const int FileId = 620756992;
    private const string Route = "/api/v1/translation-files/pl";
    private static readonly DateTimeOffset Now = new(2026, 6, 13, 0, 0, 0, TimeSpan.Zero);

    private readonly TranslationSystemApiFactory _factory;
    private GameVersionId _versionId;
    private TranslatorId _submitterId;

    public GetTranslationFileTests(TranslationSystemApiFactory factory)
    {
        _factory = factory;
    }

    public async Task InitializeAsync()
    {
        await _factory.ResetDatabaseAsync(
            "TRUNCATE translation.\"Translations\", translation.\"GameVersions\", translation.\"TranslationArtifacts\", translation.\"Translators\" CASCADE;");

        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();

        GameVersion gameVersion = GameVersion.Create(LotroNotationVersion.Create("48.0").Value, Now, []).Value;
        dbContext.GameVersions.Add(gameVersion);

        Translator submitter = Translator.Create(
            IdentityId.Create(), DisplayName.Create("Seed Author").Value, email: null, Now).Value;
        dbContext.Translators.Add(submitter);

        await dbContext.SaveChangesAsync();
        _versionId = gameVersion.Id;
        _submitterId = submitter.Id;
    }

    public Task DisposeAsync()
    {
        _factory.WriteContextSqlRecorder.BeforeCommand = null;
        return Task.CompletedTask;
    }

    [Fact]
    public async Task Get_AfterRebuild_ShouldReturn200WithApprovedNonRemovedRowsOnly()
    {
        // Arrange: only the approved, non-removed row belongs in the distributed file.
        await SeedAsync(gossipId: 1, polish: "Alfa", status: SeedStatus.Approved);
        await SeedAsync(gossipId: 2, polish: "Beta", status: SeedStatus.Draft);
        await SeedAsync(gossipId: 3, polish: "Gamma", status: SeedStatus.NeedsReview);
        await SeedAsync(gossipId: 4, polish: "Delta", status: SeedStatus.ApprovedThenRemoved);
        await RebuildAsync();

        // Act
        HttpResponseMessage response = await _factory.CreateClient().GetAsync(Route);
        string body = await response.Content.ReadAsStringAsync();

        // Assert: the endpoint's revalidation pair, not GlobalNoCacheMiddleware's no-store.
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Headers.ETag.ShouldNotBeNull();
        response.Headers.CacheControl.ShouldNotBeNull();
        response.Headers.CacheControl.Private.ShouldBeTrue();
        response.Headers.CacheControl.NoCache.ShouldBeTrue();
        response.Headers.CacheControl.NoStore.ShouldBeFalse();
        body.ShouldContain($"{FileId}||1||Alfa||NULL||NULL||1");
        body.ShouldNotContain($"{FileId}||2||");
        body.ShouldNotContain($"{FileId}||3||");
        body.ShouldNotContain($"{FileId}||4||");
    }

    [Fact]
    public async Task Get_WithMatchingIfNoneMatch_ShouldReturn304()
    {
        // Arrange
        await SeedAsync(gossipId: 1, polish: "Alfa", status: SeedStatus.Approved);
        await RebuildAsync();
        HttpResponseMessage first = await _factory.CreateClient().GetAsync(Route);
        EntityTagHeaderValue etag = first.Headers.ETag!;

        // Act: re-request with the ETag the client already holds.
        using HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.IfNoneMatch.Add(etag);
        HttpResponseMessage second = await client.GetAsync(Route);

        // Assert: a 304 restates the validator and Cache-Control (RFC 9110 §15.4.5), or caches would
        // evict the artifact.
        second.StatusCode.ShouldBe(HttpStatusCode.NotModified);
        (await second.Content.ReadAsStringAsync()).ShouldBeEmpty();
        second.Headers.ETag.ShouldBe(etag);
        second.Headers.CacheControl.ShouldNotBeNull();
        second.Headers.CacheControl.Private.ShouldBeTrue();
        second.Headers.CacheControl.NoCache.ShouldBeTrue();
        second.Headers.CacheControl.NoStore.ShouldBeFalse();
    }

    [Fact]
    public async Task Get_WithIfNoneMatchListContainingTheETag_ShouldReturn304()
    {
        // Arrange: a stale tag next to the current one (RFC 9110).
        await SeedAsync(gossipId: 1, polish: "Alfa", status: SeedStatus.Approved);
        await RebuildAsync();
        EntityTagHeaderValue etag = (await _factory.CreateClient().GetAsync(Route)).Headers.ETag!;

        // Act
        using HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.IfNoneMatch.Add(new EntityTagHeaderValue("\"stale-tag\""));
        client.DefaultRequestHeaders.IfNoneMatch.Add(etag);
        HttpResponseMessage response = await client.GetAsync(Route);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotModified);
    }

    [Fact]
    public async Task Get_WithStaleIfNoneMatch_ShouldReturn200WithCurrentContentAndETag()
    {
        // Arrange
        await SeedAsync(gossipId: 1, polish: "Alfa", status: SeedStatus.Approved);
        await RebuildAsync();
        EntityTagHeaderValue currentEtag = (await _factory.CreateClient().GetAsync(Route)).Headers.ETag!;

        // Act: the usual CLI update download.
        using HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.IfNoneMatch.Add(new EntityTagHeaderValue("\"stale-tag\""));
        HttpResponseMessage response = await client.GetAsync(Route);
        string body = await response.Content.ReadAsStringAsync();

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Headers.ETag.ShouldBe(currentEtag);
        body.ShouldContain($"{FileId}||1||Alfa||NULL||NULL||1");
    }

    [Fact]
    public async Task Get_WithWildcardIfNoneMatch_ShouldReturn304()
    {
        // Arrange
        await SeedAsync(gossipId: 1, polish: "Alfa", status: SeedStatus.Approved);
        await RebuildAsync();

        // Act: "*" matches any current representation (RFC 9110 §13.1.2).
        using HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.IfNoneMatch.Add(EntityTagHeaderValue.Any);
        HttpResponseMessage response = await client.GetAsync(Route);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotModified);
    }

    [Fact]
    public async Task Get_WithMatchingIfNoneMatch_ShouldNotQueryTheDatabase()
    {
        // Arrange
        await SeedAsync(gossipId: 1, polish: "Alfa", status: SeedStatus.Approved);
        await RebuildAsync();
        EntityTagHeaderValue etag = (await _factory.CreateClient().GetAsync(Route)).Headers.ETag!;

        using HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.IfNoneMatch.Add(etag);
        ClearRecordedSql();

        // Act
        HttpResponseMessage response = await client.GetAsync(Route);

        // Assert: one query is enough to wake a sleeping database (#1941).
        response.StatusCode.ShouldBe(HttpStatusCode.NotModified);
        _factory.ReadContextSqlRecorder.Commands.ShouldBeEmpty();
        _factory.WriteContextSqlRecorder.Commands.ShouldBeEmpty();
    }

    [Fact]
    public async Task Get_AfterARestart_ShouldQueryTheDatabaseOnlyForTheFirstFullDownload()
    {
        // Arrange: a deploy empties the memory and the disk, and the rebuild at the start builds the same file.
        await SeedAsync(gossipId: 1, polish: "Alfa", status: SeedStatus.Approved);
        await RebuildAsync();
        EntityTagHeaderValue etag = (await _factory.CreateClient().GetAsync(Route)).Headers.ETag!;
        CurrentHash().Clear();
        _factory.DeleteTranslationFileCopies();
        await RebuildAsync();

        using HttpClient playerWithTheFile = _factory.CreateClient();
        playerWithTheFile.DefaultRequestHeaders.IfNoneMatch.Add(etag);
        using HttpClient newPlayer = _factory.CreateClient();
        ClearRecordedSql();

        // Act
        HttpResponseMessage unchanged = await playerWithTheFile.GetAsync(Route);
        IReadOnlyList<string> afterTheUnchangedAnswer = _factory.ReadContextSqlRecorder.Commands;
        HttpResponseMessage firstDownload = await newPlayer.GetAsync(Route);
        IReadOnlyList<string> afterTheFirstDownload = _factory.ReadContextSqlRecorder.Commands;
        HttpResponseMessage secondDownload = await newPlayer.GetAsync(Route);
        HttpResponseMessage unchangedAgain = await playerWithTheFile.GetAsync(Route);
        IReadOnlyList<string> afterAll = _factory.ReadContextSqlRecorder.Commands;

        // Assert
        unchanged.StatusCode.ShouldBe(HttpStatusCode.NotModified);
        firstDownload.StatusCode.ShouldBe(HttpStatusCode.OK);
        secondDownload.StatusCode.ShouldBe(HttpStatusCode.OK);
        unchangedAgain.StatusCode.ShouldBe(HttpStatusCode.NotModified);
        afterTheUnchangedAnswer.ShouldBeEmpty();
        afterTheFirstDownload.Count(command => command.Contains("\"Content\"")).ShouldBe(1);
        afterAll.ShouldBe(afterTheFirstDownload);
        _factory.WriteContextSqlRecorder.Commands.ShouldBeEmpty();
    }

    [Fact]
    public async Task Get_WithNoHashHeld_ShouldReadTheStoredHashOnce()
    {
        // Arrange: a request that comes after a start and before the rebuild of that start.
        await SeedAsync(gossipId: 1, polish: "Alfa", status: SeedStatus.Approved);
        await RebuildAsync();
        EntityTagHeaderValue etag = (await _factory.CreateClient().GetAsync(Route)).Headers.ETag!;
        CurrentHash().Clear();
        using HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.IfNoneMatch.Add(etag);
        ClearRecordedSql();

        // Act
        HttpResponseMessage first = await client.GetAsync(Route);
        HttpResponseMessage second = await client.GetAsync(Route);

        // Assert: the hash and not the multi-MB column (PERF-01). The match includes the closing quote,
        // because "ContentHash" contains the bare word.
        first.StatusCode.ShouldBe(HttpStatusCode.NotModified);
        second.StatusCode.ShouldBe(HttpStatusCode.NotModified);
        string onlyCommand = _factory.ReadContextSqlRecorder.Commands.ShouldHaveSingleItem();
        onlyCommand.ShouldContain("\"ContentHash\"");
        onlyCommand.ShouldNotContain("\"Content\"");
    }

    [Fact]
    public async Task Get_AfterTheFirstBuildOfAFile_ShouldFindItWithoutReadingItsHash()
    {
        // Arrange: a 404 first, so the answer "no file yet" must not be held.
        HttpResponseMessage beforeTheBuild = await _factory.CreateClient().GetAsync(Route);
        await SeedAsync(gossipId: 1, polish: "Alfa", status: SeedStatus.Approved);
        await RebuildAsync();
        using HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.IfNoneMatch.Add(EntityTagHeaderValue.Any);
        ClearRecordedSql();

        // Act
        HttpResponseMessage response = await client.GetAsync(Route);

        // Assert
        beforeTheBuild.StatusCode.ShouldBe(HttpStatusCode.NotFound);
        response.StatusCode.ShouldBe(HttpStatusCode.NotModified);
        _factory.ReadContextSqlRecorder.Commands.ShouldBeEmpty();
    }

    [Fact]
    public async Task Get_AfterARebuildThatFailed_ShouldKeepServingTheStoredFileUnderItsTag()
    {
        // Arrange
        await SeedAsync(gossipId: 1, polish: "Alfa", status: SeedStatus.Approved);
        await RebuildAsync();
        EntityTagHeaderValue etag = (await _factory.CreateClient().GetAsync(Route)).Headers.ETag!;
        await SeedAsync(gossipId: 2, polish: "Beta", status: SeedStatus.Approved);
        BeforeTheSaveOfTheFile(() => throw new InvalidOperationException("The database went away."));
        await Should.ThrowAsync<InvalidOperationException>(RebuildAsync);
        using HttpClient playerWithTheFile = _factory.CreateClient();
        playerWithTheFile.DefaultRequestHeaders.IfNoneMatch.Add(etag);

        // Act
        HttpResponseMessage unchanged = await playerWithTheFile.GetAsync(Route);
        HttpResponseMessage download = await _factory.CreateClient().GetAsync(Route);
        string body = await download.Content.ReadAsStringAsync();

        // Assert
        unchanged.StatusCode.ShouldBe(HttpStatusCode.NotModified);
        download.StatusCode.ShouldBe(HttpStatusCode.OK);
        download.Headers.ETag.ShouldBe(etag);
        body.ShouldContain($"{FileId}||1||Alfa||NULL||NULL||1");
        body.ShouldNotContain($"{FileId}||2||");
    }

    [Fact]
    public async Task Get_AfterAFirstBuildThatFailed_ShouldStillAnswerThatThereIsNoFile()
    {
        // Arrange: only the first build inserts the file, so this save fails in another place than a later one.
        await SeedAsync(gossipId: 1, polish: "Alfa", status: SeedStatus.Approved);
        _factory.WriteContextSqlRecorder.BeforeCommand = command =>
        {
            if (command.Contains("INSERT INTO translation.\"TranslationArtifacts\""))
            {
                throw new InvalidOperationException("The database went away.");
            }
        };
        await Should.ThrowAsync<DbUpdateException>(RebuildAsync);
        using HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.IfNoneMatch.Add(EntityTagHeaderValue.Any);

        // Act: "*" matches any file, so the held hash of a file nobody stored would give a 304.
        HttpResponseMessage response = await client.GetAsync(Route);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Get_WhileARebuildIsAboutToSave_ShouldStillSendTheStoredFileUnderItsTag()
    {
        // Arrange
        await SeedAsync(gossipId: 1, polish: "Alfa", status: SeedStatus.Approved);
        await RebuildAsync();
        EntityTagHeaderValue etag = (await _factory.CreateClient().GetAsync(Route)).Headers.ETag!;
        await SeedAsync(gossipId: 2, polish: "Beta", status: SeedStatus.Approved);
        using HttpClient playerWithTheFile = _factory.CreateClient();
        playerWithTheFile.DefaultRequestHeaders.IfNoneMatch.Add(etag);
        HttpResponseMessage? unchanged = null;
        HttpResponseMessage? download = null;
        BeforeTheSaveOfTheFile(() =>
        {
            unchanged = playerWithTheFile.GetAsync(Route).GetAwaiter().GetResult();
            download = _factory.CreateClient().GetAsync(Route).GetAwaiter().GetResult();
        });

        // Act
        await RebuildAsync();

        // Assert: the tag of a file that is not stored yet would send the first player a download.
        unchanged.ShouldNotBeNull().StatusCode.ShouldBe(HttpStatusCode.NotModified);
        download.ShouldNotBeNull().StatusCode.ShouldBe(HttpStatusCode.OK);
        download.Headers.ETag.ShouldBe(etag);
        string body = await download.Content.ReadAsStringAsync();
        body.ShouldContain($"{FileId}||1||Alfa||NULL||NULL||1");
        body.ShouldNotContain($"{FileId}||2||");
    }

    [Fact]
    public async Task Get_BetweenTheSaveOfANewFileAndItsHash_ShouldSendTheNewFileUnderItsOwnTag()
    {
        // Arrange: the old hash is still held, the disk has no copy of it, and the database already has the new
        // file.
        await SeedAsync(gossipId: 1, polish: "Alfa", status: SeedStatus.Approved);
        await RebuildAsync();
        string oldHash = CurrentHash().Find("pl")!;
        await SeedAsync(gossipId: 2, polish: "Beta", status: SeedStatus.Approved);
        await RebuildAsync();
        CurrentHash().Set("pl", oldHash);

        // Act
        HttpResponseMessage response = await _factory.CreateClient().GetAsync(Route);
        string body = await response.Content.ReadAsStringAsync();

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        body.ShouldContain($"{FileId}||2||Beta||NULL||NULL||1");
        response.Headers.ETag.ShouldNotBeNull().Tag.ShouldNotBe($"\"{oldHash}\"");
        TranslationFileContentIntegrity.Matches(body, response.Headers.ETag.ToString()).ShouldBeTrue();
    }

    [Fact]
    public async Task Get_AfterADownloadFoundANewerFileInTheDatabase_ShouldAnswerTheNextClickWithoutTheDatabase()
    {
        // Arrange: the stored file is newer than the held hash, as after a save whose answer got lost.
        await SeedAsync(gossipId: 1, polish: "Alfa", status: SeedStatus.Approved);
        await RebuildAsync();
        string oldHash = CurrentHash().Find("pl")!;
        await SeedAsync(gossipId: 2, polish: "Beta", status: SeedStatus.Approved);
        await RebuildAsync();
        CurrentHash().Set("pl", oldHash);
        HttpResponseMessage download = await _factory.CreateClient().GetAsync(Route);
        using HttpClient playerWithTheNewFile = _factory.CreateClient();
        playerWithTheNewFile.DefaultRequestHeaders.IfNoneMatch.Add(download.Headers.ETag!);
        ClearRecordedSql();

        // Act
        HttpResponseMessage response = await playerWithTheNewFile.GetAsync(Route);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotModified);
        _factory.ReadContextSqlRecorder.Commands.ShouldBeEmpty();
    }

    [Fact]
    public async Task Get_WithoutToken_ShouldBeAnonymousAndReturn200()
    {
        // Arrange
        await SeedAsync(gossipId: 1, polish: "Alfa", status: SeedStatus.Approved);
        await RebuildAsync();

        // Act
        HttpResponseMessage response = await _factory.CreateClient().GetAsync(Route);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
    }

    [Fact]
    public async Task Get_WithUnsupportedLanguage_ShouldReturn400()
    {
        // Act
        HttpResponseMessage response = await _factory.CreateClient().GetAsync("/api/v1/translation-files/de");

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task Get_WhenNoArtifactBuilt_ShouldReturn404()
    {
        // Act
        HttpResponseMessage response = await _factory.CreateClient().GetAsync(Route);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotFound);
    }

    [Fact]
    public async Task Get_ETagIsTheSha256OfTheBody_SoThePatcherIntegrityCheckAcceptsIt()
    {
        // Arrange
        await SeedAsync(gossipId: 1, polish: "Zażółć gęślą jaźń", status: SeedStatus.Approved);
        await RebuildAsync();

        // Act
        HttpResponseMessage response = await _factory.CreateClient().GetAsync(Route);
        string body = await response.Content.ReadAsStringAsync();

        // Assert: the patcher refuses a body that does not hash to the ETag (AUDIT-SEC-01), so the
        // check uses its own integrity code.
        response.Headers.ETag!.IsWeak.ShouldBeFalse();
        response.Headers.ETag.Tag.ShouldBe($"\"{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(body)))}\"");
        TranslationFileContentIntegrity.Matches(body, response.Headers.ETag.ToString()).ShouldBeTrue();
    }

    [Fact]
    public async Task Get_ACompressedDownload_ShouldKeepTheStrongETagOfTheDecodedBody()
    {
        // Arrange: the desktop app asks for brotli, and it hashes the text it gets after decoding (#1381).
        await SeedAsync(gossipId: 1, polish: "Zażółć gęślą jaźń", status: SeedStatus.Approved);
        await RebuildAsync();
        using HttpRequestMessage request = new(HttpMethod.Get, Route);
        request.Headers.AcceptEncoding.Add(new StringWithQualityHeaderValue("br"));

        // Act
        HttpResponseMessage response = await _factory.CreateClient().SendAsync(request);
        await using BrotliStream decoded = new(await response.Content.ReadAsStreamAsync(), CompressionMode.Decompress);
        using StreamReader reader = new(decoded, Encoding.UTF8);
        string body = await reader.ReadToEndAsync();

        // Assert
        response.Content.Headers.ContentEncoding.ShouldBe(["br"]);
        body.ShouldContain("Zażółć gęślą jaźń");
        TranslationFileContentIntegrity.Matches(body, response.Headers.ETag?.ToString()).ShouldBeTrue();
    }

    [Fact]
    public async Task Get_FullDownload_ShouldDeclareUtf8PlainText()
    {
        // Arrange
        await SeedAsync(gossipId: 1, polish: "Alfa", status: SeedStatus.Approved);
        await RebuildAsync();

        // Act
        HttpResponseMessage response = await _factory.CreateClient().GetAsync(Route);

        // Assert: the CLI decodes the body by this charset.
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Content.Headers.ContentType.ShouldNotBeNull();
        response.Content.Headers.ContentType.MediaType.ShouldBe("text/plain");
        response.Content.Headers.ContentType.CharSet.ShouldBe("utf-8");
    }

    [Fact]
    public async Task Get_SecondFullDownload_ShouldServeTheDiskCopyWithoutQueryingTheDatabase()
    {
        // Arrange
        await SeedAsync(gossipId: 1, polish: "Alfa", status: SeedStatus.Approved);
        await RebuildAsync();
        EntityTagHeaderValue etag = (await _factory.CreateClient().GetAsync(Route)).Headers.ETag!;

        using HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.IfNoneMatch.Add(new EntityTagHeaderValue("\"stale-tag\""));
        ClearRecordedSql();

        // Act
        HttpResponseMessage response = await client.GetAsync(Route);
        string body = await response.Content.ReadAsStringAsync();

        // Assert: the content comes from the disk (PERF-09) and the hash from memory (#1941).
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        response.Headers.ETag.ShouldBe(etag);
        body.ShouldContain($"{FileId}||1||Alfa||NULL||NULL||1");
        _factory.ReadContextSqlRecorder.Commands.ShouldBeEmpty();
        _factory.WriteContextSqlRecorder.Commands.ShouldBeEmpty();
    }

    [Fact]
    public async Task Get_BurstOfConcurrentMisses_ShouldReadTheContentColumnOnceAndServeOneBody()
    {
        // Arrange: update day: no disk copy yet and every client's ETag stale at once.
        const int burstSize = 24;
        await SeedAsync(gossipId: 1, polish: "Alfa", status: SeedStatus.Approved);
        await SeedAsync(gossipId: 2, polish: "Beta", status: SeedStatus.Approved);
        await RebuildAsync();
        using HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.IfNoneMatch.Add(new EntityTagHeaderValue("\"stale-tag\""));
        _factory.ReadContextSqlRecorder.Clear();

        // Act
        HttpResponseMessage[] responses = await Task.WhenAll(
            Enumerable.Range(0, burstSize).Select(_ => client.GetAsync(Route)));
        string[] bodies = await Task.WhenAll(responses.Select(response => response.Content.ReadAsStringAsync()));

        // Assert: one database load for the whole burst, so memory does not grow with the players.
        responses.ShouldAllBe(response => response.StatusCode == HttpStatusCode.OK);
        responses.Select(response => response.Headers.ETag!.Tag).Distinct().Count().ShouldBe(1);
        bodies.Distinct().Count().ShouldBe(1);
        TranslationFileContentIntegrity.Matches(bodies[0], responses[0].Headers.ETag!.ToString()).ShouldBeTrue();
        _factory.ReadContextSqlRecorder.Commands
            .Count(command => command.Contains("\"Content\""))
            .ShouldBe(1);
    }

    [Fact]
    public async Task Get_FromTheDiskCopy_ShouldStillPassThePatcherIntegrityCheck()
    {
        // Arrange: a different encoder would change these bytes. The first download writes the copy.
        await SeedAsync(gossipId: 1, polish: "Zażółć gęślą jaźń 🐉", status: SeedStatus.Approved);
        await RebuildAsync();
        await _factory.CreateClient().GetAsync(Route);

        // Act
        HttpResponseMessage response = await _factory.CreateClient().GetAsync(Route);
        string body = await response.Content.ReadAsStringAsync();

        // Assert: the patcher's own check (AUDIT-SEC-01).
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        body.ShouldContain("Zażółć gęślą jaźń 🐉");
        response.Headers.ETag!.IsWeak.ShouldBeFalse();
        TranslationFileContentIntegrity.Matches(body, response.Headers.ETag.ToString()).ShouldBeTrue();
    }

    [Fact]
    public async Task Get_FromTheDiskCopy_ShouldSendTheExactUtf8BytesTheETagHashes()
    {
        // Arrange: raw bytes, because a string read would hide a BOM.
        await SeedAsync(gossipId: 1, polish: "Zażółć gęślą jaźń 🐉", status: SeedStatus.Approved);
        await RebuildAsync();
        await _factory.CreateClient().GetAsync(Route);

        // Act
        HttpResponseMessage response = await _factory.CreateClient().GetAsync(Route);
        byte[] body = await response.Content.ReadAsByteArrayAsync();

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        body.AsSpan().StartsWith(Encoding.UTF8.Preamble).ShouldBeFalse();
        response.Content.Headers.ContentLength.ShouldBe(body.Length);
        response.Headers.ETag!.Tag.ShouldBe($"\"{Convert.ToHexString(SHA256.HashData(body))}\"");
    }

    [Fact]
    public async Task Get_WhenTheStoredHashIsMalformed_ShouldAnswer500NotBlameTheClient()
    {
        // Arrange: a fault in our own data, not in the request, and a request that reads it after a start.
        await SeedAsync(gossipId: 1, polish: "Alfa", status: SeedStatus.Approved);
        await RebuildAsync();
        using (IServiceScope scope = _factory.Services.CreateScope())
        {
            ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
            await dbContext.Database.ExecuteSqlAsync(
                $"UPDATE translation.\"TranslationArtifacts\" SET \"ContentHash\" = {"not-a-content-hash"}");
        }

        CurrentHash().Clear();

        // Act
        HttpResponseMessage response = await _factory.CreateClient().GetAsync(Route);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.InternalServerError);
    }

    [Fact]
    public async Task Get_WhenTheDiskCopyWasDeleted_ShouldWriteItAgainFromTheDatabase()
    {
        // Arrange: something cleared the temp folder after the copy was written.
        await SeedAsync(gossipId: 1, polish: "Alfa", status: SeedStatus.Approved);
        await RebuildAsync();
        HttpResponseMessage first = await _factory.CreateClient().GetAsync(Route);
        string firstBody = await first.Content.ReadAsStringAsync();
        _factory.DeleteTranslationFileCopies();
        _factory.ReadContextSqlRecorder.Clear();

        // Act
        HttpResponseMessage second = await _factory.CreateClient().GetAsync(Route);
        string secondBody = await second.Content.ReadAsStringAsync();

        // Assert
        second.StatusCode.ShouldBe(HttpStatusCode.OK);
        second.Headers.ETag.ShouldBe(first.Headers.ETag);
        secondBody.ShouldBe(firstBody);
        _factory.ReadContextSqlRecorder.Commands
            .Count(command => command.Contains("\"Content\""))
            .ShouldBe(1);
    }

    [Fact]
    public async Task Get_AfterARebuild_ShouldKeepOnlyTheNewCopyOnDisk()
    {
        // Arrange: at full scale every copy is tens of MB, so old ones must not pile up.
        await SeedAsync(gossipId: 1, polish: "Alfa", status: SeedStatus.Approved);
        await RebuildAsync();
        await _factory.CreateClient().GetAsync(Route);
        await SeedAsync(gossipId: 2, polish: "Beta", status: SeedStatus.Approved);
        await RebuildAsync();

        // Act
        HttpResponseMessage response = await _factory.CreateClient().GetAsync(Route);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        string currentHash = response.Headers.ETag!.Tag.Trim('"');
        string[] copies = Directory.GetFiles(_factory.TranslationFileCopiesDirectory);
        copies.Length.ShouldBe(1);
        Path.GetFileName(copies[0]).ShouldContain(currentHash);
    }

    [Fact]
    public async Task Get_AfterApprovingAnotherRow_ShouldAppearInNextDownloadWithNewETag()
    {
        // Arrange
        await SeedAsync(gossipId: 1, polish: "Alfa", status: SeedStatus.Approved);
        await RebuildAsync();
        HttpResponseMessage firstDownload = await _factory.CreateClient().GetAsync(Route);
        EntityTagHeaderValue firstEtag = firstDownload.Headers.ETag!;

        // Act: no game-version change.
        await SeedAsync(gossipId: 2, polish: "Beta", status: SeedStatus.Approved);
        await RebuildAsync();
        HttpResponseMessage secondDownload = await _factory.CreateClient().GetAsync(Route);
        string body = await secondDownload.Content.ReadAsStringAsync();

        // Assert
        secondDownload.Headers.ETag.ShouldNotBe(firstEtag);
        body.ShouldContain($"{FileId}||1||Alfa||NULL||NULL||1");
        body.ShouldContain($"{FileId}||2||Beta||NULL||NULL||1");
    }

    [Fact]
    public async Task RoundTrip_ImportApproveDownload_ShouldParseIdenticallyWithThePatcher()
    {
        // Arrange: import the English baseline (admin), then approve Polish for both rows.
        using HttpClient admin = AdminClient();
        await admin.PostAsync(
            $"/api/v1/game-versions/{_versionId.Value}/import",
            ExportContent(
                $"{FileId}||1||English source one||1-2||3-4||1",
                $"{FileId}||2||English with || inside||NULL||NULL||1"));
        await ApprovePolishAsync(gossipId: 1, polish: "Polski jeden");
        await ApprovePolishAsync(gossipId: 2, polish: "Polski || dwa");
        await RebuildAsync();

        // Act: parse with the patcher's own parser.
        string body = await (await _factory.CreateClient().GetAsync(Route)).Content.ReadAsStringAsync();
        string tempFile = Path.Combine(Path.GetTempPath(), $"polish_{Guid.NewGuid():N}.txt");
        await File.WriteAllTextAsync(tempFile, body);

        try
        {
            IReadOnlyList<LotroKoniecDev.Domain.Models.Translation> parsed =
                new TranslationFileParser().ParseFile(tempFile).Value.Translations;

            // Assert
            parsed.Count.ShouldBe(2);

            LotroKoniecDev.Domain.Models.Translation one = parsed.Single(translation => translation.GossipId == 1);
            one.Content.ShouldBe("Polski jeden");
            one.ArgsOrder.ShouldBe([0, 1]);
            one.ArgsId.ShouldBe([2, 3]);
            one.IsApproved.ShouldBeTrue();

            LotroKoniecDev.Domain.Models.Translation two = parsed.Single(translation => translation.GossipId == 2);
            two.Content.ShouldBe("Polski || dwa");
            two.ArgsOrder.ShouldBeNull();
        }
        finally
        {
            File.Delete(tempFile);
        }
    }

    [Fact]
    public async Task Get_FullDownload_ShouldCountItsUncompressedSize()
    {
        // Arrange
        await SeedAsync(gossipId: 1, polish: "Zażółć gęślą jaźń", status: SeedStatus.Approved);
        await RebuildAsync();
        ConcurrentQueue<long> countedSizes = new();
        using MeterListener listener = ListenToDownloadSizes(countedSizes);

        // Act: no Accept-Encoding, so the body on the wire is the uncompressed file
        HttpResponseMessage response = await _factory.CreateClient().GetAsync(Route);
        byte[] body = await response.Content.ReadAsByteArrayAsync();

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.OK);
        countedSizes.ShouldBe([body.LongLength]);
    }

    [Fact]
    public async Task Get_WithMatchingIfNoneMatch_ShouldCountNoBytes()
    {
        // Arrange
        await SeedAsync(gossipId: 1, polish: "Alfa", status: SeedStatus.Approved);
        await RebuildAsync();
        EntityTagHeaderValue etag = (await _factory.CreateClient().GetAsync(Route)).Headers.ETag!;
        ConcurrentQueue<long> countedSizes = new();
        using MeterListener listener = ListenToDownloadSizes(countedSizes);
        using HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.IfNoneMatch.Add(etag);

        // Act
        HttpResponseMessage response = await client.GetAsync(Route);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.NotModified);
        countedSizes.ShouldBeEmpty();
    }

    private enum SeedStatus
    {
        Approved,
        Draft,
        NeedsReview,
        ApprovedThenRemoved,
    }

    private async Task SeedAsync(int gossipId, string polish, SeedStatus status)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();

        Translation row = Translation.Create(
            FragmentKey.Create(FileId, gossipId).Value,
            TranslationSource.Create("English", null, null).Value,
            _versionId,
            Now).Value;

        switch (status)
        {
            case SeedStatus.Draft:
                await dbContext.SeedProposalAsync(row, polish, _submitterId, Now);
                break;
            case SeedStatus.NeedsReview:
                await dbContext.SeedProposalAsync(row, polish, _submitterId, Now);
                row.ApplySourceChange(TranslationSource.Create("English reworded", null, null).Value, _versionId, Now);
                break;
            case SeedStatus.Approved:
                await dbContext.SeedApprovedTextAsync(row, polish, _submitterId, _submitterId, Now);
                break;
            case SeedStatus.ApprovedThenRemoved:
                await dbContext.SeedApprovedTextAsync(row, polish, _submitterId, _submitterId, Now);
                row.MarkRemoved(_versionId, Now);
                break;
        }

        await dbContext.SaveRowFirstAsync(row);
    }

    private async Task ApprovePolishAsync(int gossipId, string polish)
    {
        using IServiceScope scope = _factory.Services.CreateScope();
        ApplicationWriteDbContext dbContext = scope.ServiceProvider.GetRequiredService<ApplicationWriteDbContext>();
        Translation row = await dbContext.Translations
            .SingleAsync(translation => translation.FragmentKey.FileId == FileId && translation.FragmentKey.GossipId == gossipId);
        await dbContext.SeedApprovedTextAsync(row, polish, _submitterId, _submitterId, Now);
    }

    private async Task RebuildAsync()
    {
        IPrecomputedTranslationFileProjector builder = _factory.Services.GetRequiredService<IPrecomputedTranslationFileProjector>();
        await builder.RebuildAsync("pl", CancellationToken.None);
    }

    private CurrentTranslationFileHash CurrentHash()
        => _factory.Services.GetRequiredService<CurrentTranslationFileHash>();

    private void ClearRecordedSql()
    {
        _factory.ReadContextSqlRecorder.Clear();
        _factory.WriteContextSqlRecorder.Clear();
    }

    /// <summary>
    /// Runs <paramref name="act"/> once, right before the next rebuild saves over the stored file.
    /// </summary>
    private void BeforeTheSaveOfTheFile(Action act)
        => _factory.WriteContextSqlRecorder.BeforeCommand = command =>
        {
            if (command.Contains("UPDATE translation.\"TranslationArtifacts\""))
            {
                _factory.WriteContextSqlRecorder.BeforeCommand = null;
                act();
            }
        };

    private HttpClient AdminClient()
    {
        HttpClient client = _factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue(
            "Bearer", TranslationSystemApiFactory.CreateAccessToken(AuthConstants.Roles.Admin));
        return client;
    }

    /// <summary>
    /// Listens only to this host's meter: other hosts in the run have their own meter factories.
    /// </summary>
    private MeterListener ListenToDownloadSizes(ConcurrentQueue<long> countedSizes)
    {
        IMeterFactory meterFactory = _factory.Services.GetRequiredService<IMeterFactory>();
        MeterListener listener = new()
        {
            InstrumentPublished = (instrument, meterListener) =>
            {
                if (ReferenceEquals(instrument.Meter.Scope, meterFactory)
                    && instrument.Meter.Name is TranslationFileDownloadMetrics.MeterName)
                {
                    meterListener.EnableMeasurementEvents(instrument);
                }
            }
        };
        listener.SetMeasurementEventCallback<long>((_, measurement, _, _) => countedSizes.Enqueue(measurement));
        listener.Start();
        return listener;
    }

    private static MultipartFormDataContent ExportContent(params string[] lines)
    {
        ByteArrayContent fileContent = new(Encoding.UTF8.GetBytes(string.Join('\n', lines)));
        fileContent.Headers.ContentType = new MediaTypeHeaderValue("text/plain");
        return new MultipartFormDataContent { { fileContent, "file", "exported.txt" } };
    }
}

using System.IO.Compression;
using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Hateoas.Abstractions;
using LotroKoniecDev.Infrastructure.Network;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.Infrastructure.Tests.Integration.Tests;

/// <summary>
/// The registered client of the translation server, against a server on this computer (#1381). The
/// decompression happens inside the real handler, so a stub handler would test nothing here.
/// </summary>
public sealed class TranslationServerHttpClientTests : IAsyncLifetime
{
    private const string NetworkErrorCode = "TranslationFileSync.NetworkError";

    private const string PolishContent = "620756992||1||Zażółć gęślą jaźń||NULL||NULL||1||0123456789abcdef";

    private const string ServiceDocument =
        """{ "links": [ { "href": "https://tms.example.com/file", "rel": "translation-file", "method": "GET" } ] }""";

    /// <summary>A gzip header, then a block of a type that does not exist.</summary>
    private static readonly byte[] DamagedGzip = [0x1F, 0x8B, 0x08, 0, 0, 0, 0, 0, 0, 0, 0xFF, 0xFF, 0xFF, 0xFF];

    private static readonly byte[] DamagedBrotli = [.. Enumerable.Repeat((byte)0xFF, 64)];

    private readonly HttpListener _server = new();
    private readonly Uri _address;
    private readonly ServiceProvider _services = new ServiceCollection().AddInfrastructureServices().BuildServiceProvider();

    private ITranslationFileDownloader Downloader => _services.GetRequiredService<ITranslationFileDownloader>();

    private ITranslationSystemDiscoveryClient Discovery => _services.GetRequiredService<ITranslationSystemDiscoveryClient>();

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        _server.Close();
        await _services.DisposeAsync();
    }

    [Theory]
    [InlineData("br")]
    [InlineData("gzip")]
    public async Task FetchAsync_ACompressedFile_ShouldAskForItAndAcceptItByTheETagOfTheDecodedText(string encoding)
    {
        // Arrange
        byte[] text = Encoding.UTF8.GetBytes(PolishContent);
        Task<string?> asked = AnswerAsync(Compress(text, encoding), encoding, ETagOf(text));

        // Act
        Result<TranslationFileFetchResult> result = await Downloader.FetchAsync(_address, null, CancellationToken.None);

        // Assert
        (await asked).ShouldBe("gzip, br");
        result.IsSuccess.ShouldBeTrue();
        result.Value.Content.ShouldBe(PolishContent);
        result.Value.ETag.ShouldBe(ETagOf(text));
    }

    [Fact]
    public async Task FetchAsync_AnUnchangedFile_ShouldSendTheETagWithTheEncodingsAndTakeThe304()
    {
        // Arrange
        string eTag = ETagOf(Encoding.UTF8.GetBytes(PolishContent));
        Task<(string? ETag, string? Encodings)> asked = AnswerNotModifiedAsync(eTag);

        // Act
        Result<TranslationFileFetchResult> result = await Downloader.FetchAsync(_address, eTag, CancellationToken.None);

        // Assert
        (await asked).ShouldBe((eTag, "gzip, br"));
        result.IsSuccess.ShouldBeTrue();
        result.Value.IsModified.ShouldBeFalse();
    }

    [Theory]
    [InlineData("br")]
    [InlineData("gzip")]
    public async Task FetchAsync_TheConnectionDropsInTheMiddleOfTheBody_ShouldFailLikeABrokenAnswer(string encoding)
    {
        // Arrange: a plain socket, because on Linux HttpListener ends the body properly even when it aborts.
        using TcpListener server = new(IPAddress.Loopback, 0);
        server.Start();
        Uri address = new($"http://127.0.0.1:{((IPEndPoint)server.LocalEndpoint).Port}/");
        byte[] text = Encoding.UTF8.GetBytes(PolishContent);
        byte[] compressed = Compress(text, encoding);
        Task dropped = AnswerAndDropAsync(server, compressed[..(compressed.Length / 2)], encoding, ETagOf(text));

        // Act
        Result<TranslationFileFetchResult> result = await Downloader.FetchAsync(address, null, CancellationToken.None);

        // Assert
        await dropped;
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(NetworkErrorCode);
    }

    [Fact]
    public void Timeout_TheRegisteredClient_EndsAConnectionOrASilenceAfterTenSeconds()
    {
        // Act: nothing else limits a server that takes the request and never answers (spec 0001).
        HttpClient client = _services.GetRequiredKeyedService<HttpClient>(InfrastructureDependencyInjection.TranslationSystemHttpClientKey);

        // Assert
        client.Timeout.ShouldBe(TimeSpan.FromSeconds(10));
    }

    [Theory]
    [InlineData("br")]
    [InlineData("gzip")]
    public async Task FetchAsync_ADamagedCompressedFile_ShouldFailLikeABrokenAnswerInsteadOfThrowing(string encoding)
    {
        // Arrange
        Task<string?> asked = AnswerAsync(Damaged(encoding), encoding, ETagOf([]));

        // Act
        Result<TranslationFileFetchResult> result = await Downloader.FetchAsync(_address, null, CancellationToken.None);

        // Assert
        await asked;
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(NetworkErrorCode);
    }

    [Theory]
    [InlineData("br")]
    [InlineData("gzip")]
    public async Task FetchAsync_ACompressedFileCutShort_ShouldBeRefused(string encoding)
    {
        // Arrange
        byte[] text = Encoding.UTF8.GetBytes(PolishContent);
        byte[] compressed = Compress(text, encoding);
        Task<string?> asked = AnswerAsync(compressed[..(compressed.Length / 2)], encoding, ETagOf(text));

        // Act
        Result<TranslationFileFetchResult> result = await Downloader.FetchAsync(_address, null, CancellationToken.None);

        // Assert
        await asked;
        result.IsFailure.ShouldBeTrue();
    }

    [Fact]
    public async Task FetchAsync_ASmallBodyThatDecodesOverTheSizeCap_ShouldRejectTheDownload()
    {
        // Arrange: a few hundred bytes on the wire that would fill the memory once decoded.
        byte[] bomb = Compress(new byte[TranslationFileDownloader.MaxResponseContentBytes + 1], "br");
        Task<string?> asked = AnswerAsync(bomb, "br", ETagOf([]));

        // Act
        Result<TranslationFileFetchResult> result = await Downloader.FetchAsync(_address, null, CancellationToken.None);

        // Assert
        await asked;
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(DomainErrors.TranslationFileSync.ResponseTooLargeCode);
    }

    [Theory]
    [InlineData("br")]
    [InlineData("gzip")]
    public async Task FetchLinksAsync_ACompressedServiceDocument_ShouldReturnItsLinks(string encoding)
    {
        // Arrange
        Task<string?> asked = AnswerAsync(Compress(Encoding.UTF8.GetBytes(ServiceDocument), encoding), encoding, eTag: null);

        // Act
        Result<IReadOnlyList<DiscoveredLink>> result = await Discovery.FetchLinksAsync(_address.ToString(), CancellationToken.None);

        // Assert
        await asked;
        result.IsSuccess.ShouldBeTrue();
        result.Value.ShouldBe([new DiscoveredLink("https://tms.example.com/file", "translation-file", "GET")]);
    }

    [Theory]
    [InlineData("br")]
    [InlineData("gzip")]
    public async Task FetchLinksAsync_ADamagedCompressedServiceDocument_ShouldFailInsteadOfThrowing(string encoding)
    {
        // Arrange
        Task<string?> asked = AnswerAsync(Damaged(encoding), encoding, eTag: null);

        // Act
        Result<IReadOnlyList<DiscoveredLink>> result = await Discovery.FetchLinksAsync(_address.ToString(), CancellationToken.None);

        // Assert
        await asked;
        result.IsFailure.ShouldBeTrue();
        result.Error.Code.ShouldBe(NetworkErrorCode);
    }

    [Fact]
    public async Task GetAsync_TheClientOfTheInstallerDownload_ShouldNotAskForACompressedAnswer()
    {
        // Arrange: decompression drops the declared length, and the installer download counts its percent from it.
        HttpClient client = _services.GetRequiredService<HttpClient>();
        Task<string?> asked = AnswerAsync(Encoding.UTF8.GetBytes(PolishContent), "identity", eTag: null);

        // Act
        using HttpResponseMessage response = await client.GetAsync(_address);

        // Assert
        (await asked).ShouldBeNull();
    }

    public TranslationServerHttpClientTests()
    {
        _address = new Uri($"http://127.0.0.1:{FreePort()}/");
        _server.Prefixes.Add(_address.ToString());
        _server.Start();
    }

    /// <summary>Sends the body with no declared length, as the translation API does.</summary>
    /// <returns>The <c>Accept-Encoding</c> header of the request.</returns>
    private async Task<string?> AnswerAsync(byte[] body, string encoding, string? eTag)
    {
        HttpListenerContext context = await _server.GetContextAsync();
        string? acceptEncoding = context.Request.Headers["Accept-Encoding"];
        context.Response.ContentType = eTag is null ? MediaTypes.HateoasJson : "text/plain; charset=utf-8";
        context.Response.Headers["Content-Encoding"] = encoding;
        if (eTag is not null)
        {
            context.Response.Headers["ETag"] = eTag;
        }

        context.Response.SendChunked = true;
        await context.Response.OutputStream.WriteAsync(body);
        context.Response.Close();
        return acceptEncoding;
    }

    private async Task<(string? ETag, string? Encodings)> AnswerNotModifiedAsync(string eTag)
    {
        HttpListenerContext context = await _server.GetContextAsync();
        (string? ETag, string? Encodings) asked = (context.Request.Headers["If-None-Match"], context.Request.Headers["Accept-Encoding"]);
        context.Response.StatusCode = (int)HttpStatusCode.NotModified;
        context.Response.Headers["ETag"] = eTag;
        context.Response.Close();
        return asked;
    }

    /// <summary>Breaks the connection inside a chunk, as a lost line does: the chunk announces more bytes than it sends.</summary>
    private static async Task AnswerAndDropAsync(TcpListener server, byte[] start, string encoding, string eTag)
    {
        using Socket connection = await server.AcceptSocketAsync();
        await connection.ReceiveAsync(new byte[8192]);
        string head = "HTTP/1.1 200 OK\r\nContent-Type: text/plain; charset=utf-8\r\n"
                      + $"Content-Encoding: {encoding}\r\nETag: {eTag}\r\nTransfer-Encoding: chunked\r\n\r\n{start.Length + 100:X}\r\n";
        await connection.SendAsync(Encoding.ASCII.GetBytes(head));
        await connection.SendAsync(start);
    }

    private static byte[] Damaged(string encoding) => encoding == "br" ? DamagedBrotli : DamagedGzip;

    private static byte[] Compress(byte[] body, string encoding)
    {
        using MemoryStream compressed = new();
        using (Stream compressor = encoding == "br"
                   ? new BrotliStream(compressed, CompressionLevel.Fastest)
                   : new GZipStream(compressed, CompressionLevel.Fastest))
        {
            compressor.Write(body);
        }

        return compressed.ToArray();
    }

    private static string ETagOf(byte[] body) => $"\"{Convert.ToHexString(SHA256.HashData(body))}\"";

    private static int FreePort()
    {
        using TcpListener probe = new(IPAddress.Loopback, 0);
        probe.Start();
        return ((IPEndPoint)probe.LocalEndpoint).Port;
    }
}

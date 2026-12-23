using System.Net;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Abstractions.DatFilesServices;
using LotroKoniecDev.Application.Features.AppUpdating;
using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.Infrastructure.AppUpdating;
using LotroKoniecDev.Infrastructure.Diagnostics;
using LotroKoniecDev.Infrastructure.Network;
using LotroKoniecDev.Infrastructure.Storage;
using LotroKoniecDev.Primitives.Constants;
using Microsoft.Extensions.DependencyInjection;


namespace LotroKoniecDev.Infrastructure;

/// <summary>
/// Registers the adapters that run on any OS. A host on Windows also calls
/// <c>AddWindowsInfrastructureServices()</c> for the seven Windows ports (ADR-0033).
/// </summary>
public static class InfrastructureDependencyInjection
{
    /// <summary>
    /// The service key of the <see cref="HttpClient"/> the TMS adapters use. That client does not
    /// follow redirects, so a request cannot leave the origin we validated (#611).
    /// </summary>
    public const string TranslationSystemHttpClientKey = "translation-system";

    /// <summary>
    /// The service key of the <see cref="HttpClient"/> for error reports. It follows no redirect, so a report
    /// goes only to the address the privacy policy names (ADR-0081).
    /// </summary>
    public const string ErrorReportHttpClientKey = "error-report";

    /// <summary>
    /// The service key of the <see cref="IDesktopLogReader"/> of the installer's log, which a report of a failed
    /// update carries in place of the app's log (#1723).
    /// </summary>
    public const string InstallerLogReaderKey = "installer-log";

    /// <summary>Longer than the other clients' limit: a report can hold 256 KB, and a home upload can be slow.</summary>
    private static readonly TimeSpan ErrorReportTimeLimit = TimeSpan.FromSeconds(30);

    public static IServiceCollection AddInfrastructureServices(this IServiceCollection services)
    {
        services.AddSingleton<IGameProcessDetector, GameProcessDetector>();
        services.AddSingleton<IWriteAccessChecker, WriteAccessChecker>();
        services.AddSingleton<HttpClient>(_ => CreateHttpClient(followRedirects: true));

        // The TMS calls get their own client with redirects off (#611). The endpoint from the service
        // document is checked against the configured origin, and a 302 would walk around that check:
        // the redirect target would serve both the body and the ETag that hashes it, so the integrity
        // check (#391) would confirm the wrong file. The forum fetcher keeps redirects: it calls a
        // third-party site.
        // This client alone asks for a compressed answer (#1381): the translation file shrinks to about a
        // quarter. Decompression drops the declared length, which the installer download needs for its percent.
        services.AddKeyedSingleton<HttpClient>(
            TranslationSystemHttpClientKey,
            (_, _) => CreateHttpClient(followRedirects: false, decompression: DecompressionMethods.GZip | DecompressionMethods.Brotli));

        services.AddSingleton<IForumPageFetcher, ForumPageFetcher>();
        services.AddSingleton<ITranslationSystemDiscoveryClient>(serviceProvider =>
            new TranslationSystemDiscoveryClient(
                serviceProvider.GetRequiredKeyedService<HttpClient>(TranslationSystemHttpClientKey)));
        services.AddSingleton<ITranslationFileDownloader>(serviceProvider =>
            new TranslationFileDownloader(
                serviceProvider.GetRequiredKeyedService<HttpClient>(TranslationSystemHttpClientKey)));
        services.AddSingleton<ITranslationFileCache, TranslationFileCache>();
        services.AddSingleton<ITranslationLedger, TranslationLedger>();
        services.AddSingleton<ISubFileIterationSnapshotStore, SubFileIterationSnapshotStore>();
        services.AddSingleton<ICleanStartFiles, CleanStartFiles>();
        services.AddSingleton<IGameVersionFileStore, GameVersionFileStore>();
        services.AddSingleton<IFileHasher, FileHasher>();

        // The desktop app's update (spec 0016). GitHub sends release downloads on to another GitHub
        // host, so this client follows redirects and checks the final address itself.
        services.AddSingleton<IGitHubReleaseClient, GitHubReleaseClient>();

        // The downloads and the installer's log stay under the exe's folder, next to the app's other files
        // (spec 0016). The CLI registers both too but never calls the update or reads the log.
        string updatesFolder = Path.Combine(AppContext.BaseDirectory, AppUpdateWorkspace.FolderName);
        services.AddSingleton<IAppUpdateWorkspace>(_ => new AppUpdateWorkspace(updatesFolder, updatesFolder));
        services.AddKeyedSingleton<IDesktopLogReader>(InstallerLogReaderKey, (_, _) =>
            new DesktopLogReader(Path.Combine(updatesFolder, DesktopReleasePolicy.InstallerLogFileName), DesktopLogTail.AllLines));

        // The desktop app's error reports (spec 0020). The CLI registers the sender too but never calls it.
        services.AddKeyedSingleton<HttpClient>(ErrorReportHttpClientKey, (_, _) =>
        {
            // With no cookies either: one that Sentry set would tie two reports of one run together.
            HttpClient client = CreateHttpClient(followRedirects: false, useCookies: false);
            client.Timeout = ErrorReportTimeLimit;
            return client;
        });
        services.AddSingleton<IErrorReportSender>(serviceProvider =>
            new SentryErrorReportSender(
                serviceProvider.GetRequiredKeyedService<HttpClient>(ErrorReportHttpClientKey),
                new Uri(SentryConstants.Dsn),
                TimeProvider.System));

        // The usage statistics go to the same project, through the same client (spec 0021).
        services.AddSingleton<IUsageSessionSender>(serviceProvider =>
            new SentryUsageSessionSender(
                serviceProvider.GetRequiredKeyedService<HttpClient>(ErrorReportHttpClientKey),
                new Uri(SentryConstants.Dsn),
                TimeProvider.System));

        return services;
    }

    private static HttpClient CreateHttpClient(
        bool followRedirects, bool useCookies = true, DecompressionMethods decompression = DecompressionMethods.None)
    {
        HttpClient client = new(new HttpClientHandler
        {
            AllowAutoRedirect = followRedirects,
            UseCookies = useCookies,
            AutomaticDecompression = decompression
        });
        client.DefaultRequestHeaders.UserAgent.ParseAdd("LotroKoniecDev/1.0");
        client.Timeout = TimeSpan.FromSeconds(10);
        // A second line of defence (#394): a caller that buffers a response the default way is still
        // capped here. Today's callers set their own lower caps through BoundedResponseReader.
        client.MaxResponseContentBufferSize = TranslationFileDownloader.MaxResponseContentBytes;
        return client;
    }
}

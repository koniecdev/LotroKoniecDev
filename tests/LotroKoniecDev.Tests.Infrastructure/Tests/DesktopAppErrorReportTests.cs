using System.Net;
using System.Text;
using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.DesktopApp;
using LotroKoniecDev.DesktopApp.Presentation.Consent;
using LotroKoniecDev.DesktopApp.Presentation.ErrorReporting;
using LotroKoniecDev.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.Tests.Infrastructure.Tests;

/// <summary>
/// The report and the usage statistics in the app's real container, with only the network replaced (spec 0020,
/// spec 0021): nothing leaves the computer, and no file appears, before the player's click or consent. No test sends
/// to the real project. One class, so no two tests touch the app's data folder at once.
/// </summary>
public sealed class DesktopAppErrorReportTests
{
    private static readonly ErrorReportFailure Failure = new(
        "launch", "GameLaunch.LaunchFailed", $"'{Environment.GetFolderPath(Environment.SpecialFolder.UserProfile)}' on {Environment.MachineName} failed");

    [Fact]
    public async Task Offer_AndAnOpenPreview_SendNothingAndWriteNoFile()
    {
        // Arrange
        using CountingHandler network = new();
        using ServiceProvider serviceProvider = BuildServiceProvider(network);
        using IServiceScope scope = serviceProvider.CreateScope();
        ErrorReportViewModel report = scope.ServiceProvider.GetRequiredService<ErrorReportViewModel>();
        string[] filesBefore = AppFiles();

        // Act
        report.Offer(Failure);
        string preview = report.EventText + report.LogText;
        await Task.Delay(TimeSpan.FromMilliseconds(200));

        // Assert
        preview.ShouldNotBeEmpty();
        network.Bodies.ShouldBeEmpty();
        AppFiles().ShouldBe(filesBefore);
    }

    [Fact]
    public async Task SendAsync_OneClick_MakesOneRequestWithNoNameOfThisComputerOrItsUser()
    {
        // Arrange: the real names of this computer, read the way the app reads them.
        using CountingHandler network = new();
        using ServiceProvider serviceProvider = BuildServiceProvider(network);
        using IServiceScope scope = serviceProvider.CreateScope();
        ErrorReportViewModel report = scope.ServiceProvider.GetRequiredService<ErrorReportViewModel>();
        report.Offer(Failure);

        // Act
        await report.SendAsync();

        // Assert
        report.State.ShouldBe(ErrorReportState.Sent);
        string body = network.Bodies.ShouldHaveSingleItem();
        body.ShouldContain("'%USERPROFILE%' on <machine> failed");
        body.ShouldNotContain(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Case.Insensitive);
        body.ShouldNotContain(Environment.MachineName, Case.Insensitive);
    }

    [Fact]
    public void GetRequiredService_EachPlaceThatShowsErrors_HasAReportOfItsOwn()
    {
        // Arrange
        using ServiceProvider serviceProvider = DesktopAppDependencyInjection.BuildServiceProvider();
        using IServiceScope scope = serviceProvider.CreateScope();

        // Act
        DesktopApp.Presentation.ViewModels.MainWindowViewModel viewModel =
            scope.ServiceProvider.GetRequiredService<DesktopApp.Presentation.ViewModels.MainWindowViewModel>();

        // Assert: a new error in one place must not take away the report in another.
        new[] { viewModel.UpdateReport, viewModel.CrashReport, viewModel.PatchAndPlay.Report, viewModel.GameFolder.Report, viewModel.Settings.Report }
            .Distinct()
            .Count()
            .ShouldBe(5);
    }

    [Fact]
    public async Task UsageStatistics_WithNoConsent_SendNothingAndWriteNoFile()
    {
        // Arrange
        using CountingHandler network = new();
        using ServiceProvider serviceProvider = BuildServiceProvider(network);
        using IServiceScope scope = serviceProvider.CreateScope();
        string[] filesBefore = AppFiles();
        try
        {
            ConsentStore consent = scope.ServiceProvider.GetRequiredService<ConsentStore>();
            UsageStatisticsSession statistics = scope.ServiceProvider.GetRequiredService<UsageStatisticsSession>();

            // Act: the start of a run, as AppStart drives it, with no answer on disk.
            consent.Load();
            statistics.CloseLastRun(crashedAt: null);
            statistics.Start();
            statistics.EndCleanly();
            await Task.Delay(TimeSpan.FromMilliseconds(200));

            // Assert
            network.Bodies.ShouldBeEmpty();
            AppFiles().ShouldBe(filesBefore);
        }
        finally
        {
            DeleteConsentFiles();
        }
    }

    [Fact]
    public async Task UsageStatistics_TurnedOnAndOff_SendOneSessionWithNoNameAndDeleteTheFile()
    {
        // Arrange
        using CountingHandler network = new();
        using ServiceProvider serviceProvider = BuildServiceProvider(network);
        using IServiceScope scope = serviceProvider.CreateScope();
        string sessionFile = Path.Combine(DesktopAppDependencyInjection.DataFolder, "session.json");
        try
        {
            ConsentStore consent = scope.ServiceProvider.GetRequiredService<ConsentStore>();
            UsageStatisticsSession statistics = scope.ServiceProvider.GetRequiredService<UsageStatisticsSession>();
            consent.Load();
            statistics.Start();

            // Act
            consent.SetUsageStatistics(true);

            // The app ends a send and turns a switch on one UI thread; here the send must end first.
            await WaitUntil(() => network.Bodies.Count > 0 && HoldsNoPendingUpdate(sessionFile));
            bool keptWhileOn = File.Exists(sessionFile);
            consent.SetUsageStatistics(false);

            // Assert: the file named in the privacy policy, and gone with the switch.
            string body = network.Bodies.ShouldHaveSingleItem();
            body.ShouldContain("\"type\":\"session\"");
            body.ShouldNotContain(Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), Case.Insensitive);
            body.ShouldNotContain(Environment.MachineName, Case.Insensitive);
            keptWhileOn.ShouldBeTrue();
            File.Exists(sessionFile).ShouldBeFalse();
        }
        finally
        {
            DeleteConsentFiles();
        }
    }

    private static ServiceProvider BuildServiceProvider(HttpMessageHandler network) =>
        DesktopAppDependencyInjection.BuildServiceProvider(services => services.AddKeyedSingleton(
            InfrastructureDependencyInjection.ErrorReportHttpClientKey, new HttpClient(network, disposeHandler: false)));

    private static void DeleteConsentFiles()
    {
        foreach (string path in new[] { "consent.json", "session.json" }.Select(name => Path.Combine(DesktopAppDependencyInjection.DataFolder, name)))
        {
            // File.Delete throws on a folder that is not there.
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
    }

    private static bool HoldsNoPendingUpdate(string sessionFile)
    {
        try
        {
            return File.Exists(sessionFile) && File.ReadAllText(sessionFile).Contains("\"pending\":[]", StringComparison.Ordinal);
        }
        catch (IOException)
        {
            // The store replaces the file at that moment.
            return false;
        }
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        using CancellationTokenSource timeout = new(TimeSpan.FromSeconds(10));
        while (!condition())
        {
            await Task.Delay(TimeSpan.FromMilliseconds(10), timeout.Token);
        }
    }

    private static string[] AppFiles() => Directory.Exists(DesktopAppDependencyInjection.DataFolder)
        ? Directory.GetFiles(DesktopAppDependencyInjection.DataFolder, "*", SearchOption.AllDirectories)
        : [];

    private sealed class CountingHandler : HttpMessageHandler
    {
        public List<string> Bodies { get; } = [];

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            Bodies.Add(Encoding.UTF8.GetString(await request.Content!.ReadAsByteArrayAsync(cancellationToken)));
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }
}

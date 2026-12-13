using System.Net;
using System.Text;
using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.DesktopApp;
using LotroKoniecDev.DesktopApp.Presentation.ErrorReporting;
using LotroKoniecDev.Infrastructure;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.Tests.Infrastructure.Tests;

/// <summary>
/// The report in the app's real container, with only the network replaced (spec 0020): nothing leaves the
/// computer, and no file appears, before the player's click. No test sends to the real project.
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
        new[] { viewModel.UpdateReport, viewModel.PatchAndPlay.Report, viewModel.GameFolder.Report, viewModel.Settings.Report }
            .Distinct()
            .Count()
            .ShouldBe(4);
    }

    private static ServiceProvider BuildServiceProvider(HttpMessageHandler network) =>
        DesktopAppDependencyInjection.BuildServiceProvider(services => services.AddKeyedSingleton(
            InfrastructureDependencyInjection.ErrorReportHttpClientKey, new HttpClient(network, disposeHandler: false)));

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

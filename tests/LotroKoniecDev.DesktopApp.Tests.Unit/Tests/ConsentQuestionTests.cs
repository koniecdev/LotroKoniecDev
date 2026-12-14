using Avalonia.Controls;
using Avalonia.LogicalTree;
using Avalonia.Threading;
using LotroKoniecDev.DesktopApp.Presentation.Consent;
using LotroKoniecDev.DesktopApp.Tests.Unit.Shared;

namespace LotroKoniecDev.DesktopApp.Tests.Unit.Tests;

/// <summary>The question after the main window opens (spec 0021, "The question").</summary>
/// <remarks>Every window closes in a <c>finally</c>: the session is shared.</remarks>
[Collection(HeadlessSessionCollection.Name)]
public sealed class ConsentQuestionTests
{
    private readonly HeadlessSessionFixture _fixture;
    private readonly ViewModelBuilder _builder = new();

    [Fact]
    public async Task Show_TheQuestion_HasTwoUntickedBoxesUnderPolishTextsAndDalej()
    {
        (string? Title, bool?[] Boxes, List<string?> Texts, object? Continue) shown = await _fixture.Session.Dispatch(
            () => WithWindow(window => (
                window.Title,
                window.GetLogicalDescendants().OfType<CheckBox>().Select(box => box.IsChecked).ToArray(),
                window.GetLogicalDescendants().OfType<TextBlock>().Select(text => text.Text).ToList(),
                window.FindControl<Button>("ConsentContinueButton")?.Content)),
            CancellationToken.None);

        // Never ticked in advance (Planet49), one box per purpose.
        shown.Title.ShouldBe("Zgody");
        shown.Boxes.ShouldBe([false, false]);
        shown.Texts.ShouldContain("Wysyłaj raporty o błędach automatycznie");
        shown.Texts.ShouldContain("Wysyłaj statystyki użycia");
        shown.Texts.ShouldContain(text => text != null && text.Contains("w każdej chwili zmienić w ustawieniach programu", StringComparison.Ordinal));
        shown.Continue.ShouldBe("Dalej");
    }

    [Fact]
    public async Task Continue_WithNoBoxTicked_SavesBothOffAndCloses()
    {
        // Arrange
        _builder.Consent.MarkAsked();

        // Act
        bool closed = await _fixture.Session.Dispatch(
            () => WithWindow(window =>
            {
                Click(window, "ConsentContinueButton");
                return !window.IsVisible;
            }),
            CancellationToken.None);

        // Assert
        closed.ShouldBeTrue();
        _builder.Consent.AllowsCrashReports.ShouldBeFalse();
        _builder.Consent.AllowsUsageStatistics.ShouldBeFalse();
        _builder.ConsentFile.WriteCount.ShouldBe(2);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void Continue_TheTickedBoxes_TurnsOnOnlyThosePurposes(bool crashReports, bool usageStatistics)
    {
        // Arrange
        ConsentViewModel viewModel = _builder.ConsentQuestion();
        viewModel.AllowsCrashReports = crashReports;
        viewModel.AllowsUsageStatistics = usageStatistics;

        // Act
        bool saved = viewModel.Continue();

        // Assert
        saved.ShouldBeTrue();
        _builder.Consent.AllowsCrashReports.ShouldBe(crashReports);
        _builder.Consent.AllowsUsageStatistics.ShouldBe(usageStatistics);
    }

    [Fact]
    public void Continue_AWriteThatFails_StaysOpenWithTheErrorAndAReport()
    {
        // Arrange
        _builder.ConsentFile.WriteFailure = new IOException("the disk is full");
        ConsentViewModel viewModel = _builder.ConsentQuestion();
        bool closeRequested = false;
        viewModel.CloseRequested += (_, _) => closeRequested = true;
        viewModel.AllowsUsageStatistics = true;

        // Act
        bool saved = viewModel.Continue();

        // Assert: the answer still holds until the app closes.
        saved.ShouldBeFalse();
        closeRequested.ShouldBeFalse();
        viewModel.ErrorText.ShouldBe("Nie udało się zapisać zgody. Twój wybór działa do zamknięcia programu.");
        viewModel.Report.EventText.ShouldContain("Consent.SaveFailed");
        _builder.Consent.AllowsUsageStatistics.ShouldBeTrue();
    }

    [Fact]
    public async Task Close_ByThePlayer_SavesNothing()
    {
        // Arrange
        _builder.Consent.MarkAsked();

        // Act
        await _fixture.Session.Dispatch(
            () => WithWindow(window =>
            {
                window.FindControl<CheckBox>("UsageStatisticsBox")!.IsChecked = true;
                window.Close();
                return true;
            }),
            CancellationToken.None);

        // Assert
        _builder.Consent.AllowsUsageStatistics.ShouldBeFalse();
        _builder.ConsentFile.WriteCount.ShouldBe(1);
    }

    [Fact]
    public void OpenPrivacyPolicy_ExplorerDoesNotStart_ShowsTheAddress()
    {
        // Arrange
        _builder.Explorer.Open(Arg.Any<string>()).Returns(false);
        ConsentViewModel viewModel = _builder.ConsentQuestion();

        // Act
        viewModel.OpenPrivacyPolicyCommand.Execute(null);

        // Assert
        viewModel.ErrorText.ShouldBe("Nie udało się otworzyć: https://auth.lotro-translator.pl/Account/PrivacyPolicy#desktop-app");
    }

    public ConsentQuestionTests(HeadlessSessionFixture fixture)
    {
        _fixture = fixture;
    }

    private T WithWindow<T>(Func<ConsentWindow, T> act)
    {
        ConsentWindow window = new() { DataContext = _builder.ConsentQuestion() };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        try
        {
            return act(window);
        }
        finally
        {
            window.Close();
        }
    }

    private static void Click(Window window, string buttonName)
    {
        Button button = window.FindControl<Button>(buttonName)!;
        button.Command!.Execute(button.CommandParameter);
        Dispatcher.UIThread.RunJobs();
    }
}

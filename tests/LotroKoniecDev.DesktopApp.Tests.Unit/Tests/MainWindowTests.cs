using Avalonia;
using Avalonia.Controls;
using Avalonia.Headless;
using Avalonia.Input;
using Avalonia.LogicalTree;
using Avalonia.Interactivity;
using Avalonia.Threading;
using Avalonia.VisualTree;
using LotroKoniecDev.Application;
using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.Application.Features.GameLaunching;
using LotroKoniecDev.Application.Features.TranslationFileSyncing;
using LotroKoniecDev.DesktopApp.Presentation.ErrorReporting;
using LotroKoniecDev.DesktopApp.Presentation.ViewModels;
using LotroKoniecDev.DesktopApp.Presentation.Views;
using LotroKoniecDev.DesktopApp.Tests.Unit.Shared;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Domain.Models;
using LotroKoniecDev.Primitives.Enums;
using LotroKoniecDev.Tests.Shared;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.DesktopApp.Tests.Unit.Tests;

/// <summary>
/// The main window: a title, the status line, the one run button „Graj” and a progress bar with its
/// percent, the first-run panel, the risk note, the settings button and the line the start window
/// hands over about the update, with Polish labels (#41, #42, #43, #45, #1668, #1679).
/// </summary>
/// <remarks>
/// Every window closes in a <c>finally</c>: the session is shared, so a failed check must not leave a
/// window open for the next test.
/// </remarks>
[Collection(HeadlessSessionCollection.Name)]
public sealed class MainWindowTests
{
    /// <summary>The longest line the start window hands over, from a failed install.</summary>
    private const string LongestUpdateReason =
        "Aktualizacja się nie udała: instalator zakończył pracę z błędem (szczegóły w pliku update-install.log w folderze updates programu). "
        + "Częstą przyczyną jest program antywirusowy: sprawdź, czy nie blokuje „LOTRO po Polsku”. "
        + "Program działa dalej w wersji 0.2.0 i spróbuje ponownie przy następnym uruchomieniu.";

    /// <summary>The usable height of a 1080p laptop screen at 150%, rounded up (#1463).</summary>
    private static readonly PixelRect LaptopWorkArea = new(0, 0, 1920, 690);

    private readonly HeadlessSessionFixture _fixture;

    [Fact]
    public async Task Show_WithAFreshViewModel_TitlesTheWindowAndLabelsTheStatusLine()
    {
        (string? Title, List<string?> Texts) shown = await _fixture.Session.Dispatch(
            () =>
            {
                MainWindow window = ShowWith(CreateViewModel());
                try
                {
                    return (window.Title, window.GetLogicalDescendants().OfType<TextBlock>().Select(text => text.Text).ToList());
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        shown.Title.ShouldBe("LOTRO po Polsku");
        shown.Texts.ShouldContain("Status:");
    }

    [Fact]
    public async Task Show_WithAFreshViewModel_BindsTheStatusLineToTheViewModel()
    {
        string? status = await _fixture.Session.Dispatch(
            () =>
            {
                MainWindow window = ShowWith(CreateViewModel());
                try
                {
                    return window.FindControl<TextBlock>("StatusText")?.Text;
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        status.ShouldBe("Gotowe.");
    }

    [Fact]
    public async Task Show_WithAFreshViewModel_ShowsNoVersionLine()
    {
        List<string?> texts = await _fixture.Session.Dispatch(
            () =>
            {
                MainWindow window = ShowWith(CreateViewModel());
                try
                {
                    return window.GetLogicalDescendants().OfType<TextBlock>().Select(text => text.Text).ToList();
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        // The app knows neither version (#1783).
        texts.ShouldNotContain("—");
        texts.ShouldNotContain("Wersja gry:");
        texts.ShouldNotContain("Wersja tłumaczenia:");
    }

    [Fact]
    public async Task Show_WithAFreshViewModel_ShowsNoLauncherNotice()
    {
        List<string?> texts = await _fixture.Session.Dispatch(
            () =>
            {
                MainWindow window = ShowWith(CreateViewModel());
                try
                {
                    return window.GetLogicalDescendants().OfType<TextBlock>().Select(text => text.Text).ToList();
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        // The player cannot check the launcher, so a notice would give them nothing to do (#1783, ADR-0069).
        string.Join('\n', texts).ShouldNotContain("LotroLauncher.exe");
    }

    [Fact]
    public async Task Show_WithASavedGame_ShowsGrajInPolishEnabledAndAcrossTheWholeRow()
    {
        (object? Content, bool IsEnabled, double Width, double RowWidth) button = await _fixture.Session.Dispatch(
            async () =>
            {
                MainWindowViewModel viewModel = CreateViewModel();
                MainWindow window = ShowWith(viewModel);
                try
                {
                    await viewModel.GameFolder.StartAsync();
                    Dispatcher.UIThread.RunJobs();
                    Button found = window.FindControl<Button>("PlayButton").ShouldNotBeNull();
                    Control row = found.Parent.ShouldBeAssignableTo<Control>().ShouldNotBeNull();
                    return (found.Content, found.IsEffectivelyEnabled, found.Bounds.Width, row.Bounds.Width);
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        // "Graj" is the wiki's word for the one click a player makes (Wersje systemu).
        button.Content.ShouldBe("Graj");
        button.IsEnabled.ShouldBeTrue();
        button.RowWidth.ShouldBeGreaterThan(0);
        button.Width.ShouldBe(button.RowWidth);
    }

    [Fact]
    public async Task Show_TheTranslationSavedOff_ShowsTheLineOnceTheStartLoadsTheSettings()
    {
        // Arrange: as AppStart hands over, the window is built before the first-run panel loads the settings.
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        builder.SettingsFile.Contents = ViewModelBuilder.SettingsJson(
            gameFolder: ViewModelBuilder.SavedGameFolder, translationEnabled: false);

        (bool Visible, string? Text) line = await _fixture.Session.Dispatch(
            async () =>
            {
                MainWindowViewModel viewModel = builder.MainWindow();
                MainWindow window = ShowWith(viewModel);
                try
                {
                    // Act
                    await viewModel.GameFolder.StartAsync();
                    Dispatcher.UIThread.RunJobs();
                    TextBlock text = window.FindControl<TextBlock>("TranslationOffText")!;
                    return (text.IsVisible, text.Text);
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        // Assert
        line.Visible.ShouldBeTrue();
        line.Text.ShouldBe("Spolszczenie jest wyłączone. Włączysz je w „Ustawieniach”.");
    }

    [Fact]
    public async Task Show_TheTranslationOn_HidesTheLine()
    {
        bool visible = await _fixture.Session.Dispatch(
            async () =>
            {
                MainWindowViewModel viewModel = CreateViewModel();
                MainWindow window = ShowWith(viewModel);
                try
                {
                    await viewModel.GameFolder.StartAsync();
                    Dispatcher.UIThread.RunJobs();
                    return window.FindControl<TextBlock>("TranslationOffText")!.IsVisible;
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        visible.ShouldBeFalse();
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public async Task Show_TheQuestionAboutAProtectedFolder_OffersTheTextFileAloneOnlyForAPatch(bool offersGameFileOnly, bool expected)
    {
        (bool Button, bool Note) shown = await _fixture.Session.Dispatch(
            () =>
            {
                MainWindowViewModel viewModel = CreateViewModel();
                MainWindow window = ShowWith(viewModel);
                try
                {
                    _ = viewModel.PatchAndPlay.Access.AskAsync(@"C:\Program Files (x86)\LOTRO", offersGameFileOnly);
                    Dispatcher.UIThread.RunJobs();
                    return (
                        window.FindControl<Button>("AllowGameFileOnlyButton")!.IsVisible,
                        window.FindControl<TextBlock>("AllowGameFileOnlyNote")!.IsVisible);
                }
                finally
                {
                    viewModel.PatchAndPlay.Access.Withdraw();
                    window.Close();
                }
            },
            CancellationToken.None);

        // A clean start renames the game file, which only the whole folder allows (owner decision of 2026-12-15).
        shown.Button.ShouldBe(expected);
        shown.Note.ShouldBe(expected);
    }

    [Fact]
    public async Task Show_WithASavedGame_HasNoButtonThatOnlyAppliesTheTranslation()
    {
        (bool NamedFound, IReadOnlyList<object?> Labels) buttons = await _fixture.Session.Dispatch(
            async () =>
            {
                MainWindowViewModel viewModel = CreateViewModel();
                MainWindow window = ShowWith(viewModel);
                try
                {
                    await viewModel.GameFolder.StartAsync();
                    Dispatcher.UIThread.RunJobs();
                    IReadOnlyList<object?> labels = window.GetLogicalDescendants().OfType<Button>().Select(found => found.Content).ToList();
                    return (window.FindControl<Button>("PatchButton") is not null, labels);
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        // "Graj" applies the translation and starts the game, so a second run button only makes the player guess (#1668).
        buttons.NamedFound.ShouldBeFalse();
        buttons.Labels.ShouldNotContain("Nałóż spolszczenie");
    }

    [Fact]
    public async Task Show_WithNoGameFolderYet_DisablesGraj()
    {
        bool? isEnabled = await _fixture.Session.Dispatch(
            async () =>
            {
                MainWindowViewModel viewModel = new ViewModelBuilder().MainWindow();
                MainWindow window = ShowWith(viewModel);
                try
                {
                    await viewModel.GameFolder.StartAsync();
                    Dispatcher.UIThread.RunJobs();
                    return window.FindControl<Button>("PlayButton")?.IsEffectivelyEnabled;
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        isEnabled.ShouldBe(false);
    }

    [Theory]
    [InlineData(0, "0%")]
    [InlineData(60, "60%")]
    [InlineData(100, "100%")]
    public async Task Percent_WhenTheProgressBarChanges_MovesTheBarAndItsLabel(int percent, string expectedLabel)
    {
        (double? BarValue, string? Label) progress = await _fixture.Session.Dispatch(
            () =>
            {
                MainWindowViewModel viewModel = CreateViewModel();
                MainWindow window = ShowWith(viewModel);
                try
                {
                    viewModel.Progress.Percent = percent;
                    Dispatcher.UIThread.RunJobs();

                    return (
                        window.FindControl<ProgressBar>("PatchProgressBar")?.Value,
                        window.FindControl<TextBlock>("ProgressText")?.Text);
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        progress.BarValue.ShouldBe(percent);
        progress.Label.ShouldBe(expectedLabel);
    }

    [Fact]
    public async Task Show_Always_ShowsTheWholeRiskNoteAboveGraj()
    {
        (string Text, int DrawnLength, bool IsTrimmed, double TextWidth, double Width, double Height, double Bottom, double PlayTop) note = await _fixture.Session.Dispatch(
            () =>
            {
                MainWindow window = ShowWith(CreateViewModel());
                try
                {
                    TextBlock risk = window.FindControl<TextBlock>("RiskNoticeText").ShouldNotBeNull();
                    Button play = window.FindControl<Button>("PlayButton").ShouldNotBeNull();
                    return (
                        risk.Text.ShouldNotBeNull(),
                        risk.TextLayout.TextLines.Sum(line => line.Length),
                        risk.TextLayout.TextLines.Any(line => line.HasCollapsed),
                        risk.TextLayout.Width,
                        risk.Bounds.Width,
                        risk.Bounds.Height,
                        ScreenEdges(window, risk).Bottom,
                        ScreenEdges(window, play).Top);
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        // The CLI's LEGAL-12 sentence word for word (spec 0011).
        note.Text.ShouldBe(
            "Spolszczenie modyfikuje pliki gry — formalnie regulamin LOTRO nie przewiduje takich modyfikacji, " +
            "choć przez ponad dekadę działania analogicznych projektów (rosyjskiego i hiszpańskiego) " +
            "nie odnotowano za nie banów. Korzystasz na własną odpowiedzialność.");
        // Whole: no line or height limit drops a line, no "…" ends one, and none runs past the window's edge.
        // The layout counts the end of the paragraph as one more character.
        note.DrawnLength.ShouldBeGreaterThanOrEqualTo(note.Text.Length);
        note.IsTrimmed.ShouldBeFalse();
        note.TextWidth.ShouldBeLessThanOrEqualTo(note.Width);
        note.Height.ShouldBeGreaterThan(0);
        note.Bottom.ShouldBeLessThanOrEqualTo(note.PlayTop);
    }

    [Fact]
    public async Task Show_Always_KeepsTheRiskNoteBetweenTheWindowsSides()
    {
        (double Left, double Right, double WindowWidth) note = await _fixture.Session.Dispatch(
            () =>
            {
                MainWindow window = ShowWith(CreateViewModel());
                try
                {
                    TextBlock risk = window.FindControl<TextBlock>("RiskNoticeText").ShouldNotBeNull();
                    double left = risk.TranslatePoint(new Point(0, 0), window).ShouldNotBeNull().X;
                    return (left, left + risk.Bounds.Width, window.ClientSize.Width);
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        // The window does not scroll sideways, so whatever is past a side cannot be read.
        note.Left.ShouldBeGreaterThanOrEqualTo(0);
        note.Right.ShouldBeLessThanOrEqualTo(note.WindowWidth);
    }

    [Fact]
    public async Task Show_WithASavedGame_HidesTheGameFolderPanel()
    {
        bool? panelVisible = await _fixture.Session.Dispatch(
            async () =>
            {
                MainWindowViewModel viewModel = CreateViewModel();
                MainWindow window = ShowWith(viewModel);
                try
                {
                    await viewModel.GameFolder.StartAsync();
                    Dispatcher.UIThread.RunJobs();
                    return window.FindControl<StackPanel>("GameFolderPanel")?.IsVisible;
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        panelVisible.ShouldBe(false);
    }

    [Fact]
    public async Task Show_WithNoSavedGame_StartsTheSearchOnItsOwnAndAsksInPolish()
    {
        string scannedFolder = ViewModelBuilder.Rooted("Gry", "LOTRO");
        (bool? PanelVisible, string? Prompt, object? Confirm, object? Decline, object? ChooseFolder) panel =
            await _fixture.Session.Dispatch(
                async () =>
                {
                    MainWindowViewModel viewModel = new ViewModelBuilder()
                        .Locating(ViewModelBuilder.Location(scannedFolder, DatFileSource.DiskScan))
                        .MainWindow();

                    // No StartAsync here: opening the window must start the first run (#43).
                    MainWindow window = ShowWith(viewModel);
                    try
                    {
                        await WaitUntil(() => viewModel.GameFolder.IsQuestionVisible);
                        return (
                            window.FindControl<StackPanel>("GameFolderPanel")?.IsVisible,
                            window.FindControl<TextBlock>("GameFolderPromptText")?.Text,
                            window.FindControl<Button>("ConfirmGameFolderButton")?.Content,
                            window.FindControl<Button>("DeclineGameFolderButton")?.Content,
                            window.FindControl<Button>("ChooseGameFolderButton")?.Content);
                    }
                    finally
                    {
                        window.Close();
                    }
                },
                CancellationToken.None);

        panel.PanelVisible.ShouldBe(true);
        panel.Prompt.ShouldNotBeNull().ShouldStartWith($"Znaleziono grę w folderze {scannedFolder}");
        panel.Confirm.ShouldBe("Tak");
        panel.Decline.ShouldBe("Nie");
        panel.ChooseFolder.ShouldBe("Wybierz folder gry…");
    }

    [Fact]
    public async Task ClickTak_OnTheQuestion_SavesTheFolderAndHidesThePanel()
    {
        string scannedFolder = ViewModelBuilder.Rooted("Gry", "LOTRO");
        ViewModelBuilder builder = new ViewModelBuilder().Locating(ViewModelBuilder.Location(scannedFolder, DatFileSource.DiskScan));
        bool? panelVisible = await _fixture.Session.Dispatch(
            async () =>
            {
                MainWindowViewModel viewModel = builder.MainWindow();
                MainWindow window = ShowWith(viewModel);
                try
                {
                    await WaitUntil(() => viewModel.GameFolder.IsQuestionVisible);
                    Button confirm = window.FindControl<Button>("ConfirmGameFolderButton").ShouldNotBeNull();
                    confirm.Command.ShouldNotBeNull().Execute(confirm.CommandParameter);
                    Dispatcher.UIThread.RunJobs();
                    return window.FindControl<StackPanel>("GameFolderPanel")?.IsVisible;
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        panelVisible.ShouldBe(false);
        builder.Store.Current.GameFolder.ShouldBe(scannedFolder);
    }

    [Fact]
    public async Task ClickWybierzFolderGry_OnAFolderThatHoldsTheGame_SavesItAndHidesThePanel()
    {
        string pickedFolder = ViewModelBuilder.Rooted("Moje gry", "LOTRO");
        ViewModelBuilder builder = new ViewModelBuilder().PickingFolder(pickedFolder);
        builder.Files.AddGame(pickedFolder);
        bool? panelVisible = await _fixture.Session.Dispatch(
            async () =>
            {
                MainWindowViewModel viewModel = builder.MainWindow();
                MainWindow window = ShowWith(viewModel);
                try
                {
                    await Settle(viewModel);
                    Button chooseFolder = window.FindControl<Button>("ChooseGameFolderButton").ShouldNotBeNull();
                    chooseFolder.Command.ShouldNotBeNull().Execute(chooseFolder.CommandParameter);
                    Dispatcher.UIThread.RunJobs();
                    return window.FindControl<StackPanel>("GameFolderPanel")?.IsVisible;
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        panelVisible.ShouldBe(false);
        builder.Store.Current.GameFolder.ShouldBe(pickedFolder);
    }

    [Fact]
    public async Task Show_WithNoGameFound_ShowsSzukajPonownieBesideTheFolderButton()
    {
        (object? Content, bool InsidePanel, bool OnTheFolderButtonsRow, bool Visible, bool Enabled) button =
            await _fixture.Session.Dispatch(
                async () =>
                {
                    MainWindowViewModel viewModel = new ViewModelBuilder().MainWindow();
                    MainWindow window = ShowWith(viewModel);
                    try
                    {
                        await Settle(viewModel);
                        StackPanel panel = window.FindControl<StackPanel>("GameFolderPanel").ShouldNotBeNull();
                        Button chooseFolder = window.FindControl<Button>("ChooseGameFolderButton").ShouldNotBeNull();
                        Button found = window.FindControl<Button>("SearchAgainButton").ShouldNotBeNull();
                        Point at = found.TranslatePoint(new Point(0, 0), window)!.Value;
                        Point chooseFolderAt = chooseFolder.TranslatePoint(new Point(0, 0), window)!.Value;
                        return (
                            found.Content,
                            panel.IsVisualAncestorOf(found),
                            at.Y == chooseFolderAt.Y && at.X > chooseFolderAt.X,
                            found.IsEffectivelyVisible,
                            found.IsEffectivelyEnabled);
                    }
                    finally
                    {
                        window.Close();
                    }
                },
                CancellationToken.None);

        button.Content.ShouldBe("Szukaj ponownie");
        button.InsidePanel.ShouldBeTrue();
        button.OnTheFolderButtonsRow.ShouldBeTrue();
        button.Visible.ShouldBeTrue();
        button.Enabled.ShouldBeTrue();
    }

    [Fact]
    public async Task Show_WithASavedGame_HidesSzukajPonownie()
    {
        bool? visible = await _fixture.Session.Dispatch(
            async () =>
            {
                MainWindowViewModel viewModel = CreateViewModel();
                MainWindow window = ShowWith(viewModel);
                try
                {
                    await Settle(viewModel);
                    return window.FindControl<Button>("SearchAgainButton")?.IsEffectivelyVisible;
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        visible.ShouldBe(false);
    }

    [Fact]
    public async Task OpenSettings_WhileTheSearchRuns_TurnsSzukajPonownieBackOn()
    {
        // Arrange: the settings window drops the search, and the button must hear that it may search again.
        using ManualResetEventSlim searchEnds = new();
        ViewModelBuilder builder = new();
        builder.Locator.LocateAll(Arg.Any<Action<string>?>()).Returns(_ =>
        {
            searchEnds.Wait(TimeSpan.FromSeconds(10));
            return Result.Success<IReadOnlyList<DatFileLocation>>([]);
        });

        // Act
        (bool DuringTheSearch, bool AfterTheSettingsOpened) enabled = await _fixture.Session.Dispatch(
            () =>
            {
                MainWindowViewModel viewModel = builder.MainWindow();
                MainWindow window = ShowWith(viewModel);
                try
                {
                    Button button = window.FindControl<Button>("SearchAgainButton").ShouldNotBeNull();
                    bool duringTheSearch = button.IsEffectivelyEnabled;
                    viewModel.OpenSettings();
                    Dispatcher.UIThread.RunJobs();
                    return (duringTheSearch, button.IsEffectivelyEnabled);
                }
                finally
                {
                    searchEnds.Set();
                    window.Close();
                }
            },
            CancellationToken.None);

        // Assert
        enabled.DuringTheSearch.ShouldBeFalse();
        enabled.AfterTheSettingsOpened.ShouldBeTrue();
    }

    [Fact]
    public async Task Show_WithSeveralInstalls_ShowsOneButtonPerInstall()
    {
        List<string?> folders = await _fixture.Session.Dispatch(
            async () =>
            {
                MainWindowViewModel viewModel = new ViewModelBuilder()
                    .Locating(
                        ViewModelBuilder.Location(ViewModelBuilder.Rooted("A", "LOTRO"), DatFileSource.Steam),
                        ViewModelBuilder.Location(ViewModelBuilder.Rooted("B", "LOTRO"), DatFileSource.DiskScan))
                    .MainWindow();
                MainWindow window = ShowWith(viewModel);
                try
                {
                    await WaitUntil(() => viewModel.GameFolder.IsCandidateListVisible);
                    ItemsControl list = window.FindControl<ItemsControl>("GameFolderCandidates").ShouldNotBeNull();
                    return list.GetVisualDescendants().OfType<Button>()
                        .Select(button => (button.DataContext as GameFolderCandidateViewModel)?.Folder)
                        .ToList();
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        folders.ShouldBe([ViewModelBuilder.Rooted("A", "LOTRO"), ViewModelBuilder.Rooted("B", "LOTRO")]);
    }

    [Fact]
    public async Task ClickUstawienia_Always_OpensTheSettingsWindowOverTheMainWindow()
    {
        (string? Label, string? SettingsTitle, string? GameFolder) settings = await _fixture.Session.Dispatch(
            () =>
            {
                MainWindow window = ShowWith(CreateViewModel());
                try
                {
                    Button button = window.FindControl<Button>("SettingsButton").ShouldNotBeNull();
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Dispatcher.UIThread.RunJobs();
                    SettingsWindow? opened = window.OwnedWindows.OfType<SettingsWindow>().SingleOrDefault();
                    return (button.Content as string, opened?.Title, opened?.FindControl<TextBox>("GameFolderBox")?.Text);
                }
                finally
                {
                    foreach (Window owned in window.OwnedWindows.ToList())
                    {
                        owned.Close();
                    }

                    window.Close();
                }
            },
            CancellationToken.None);

        settings.Label.ShouldBe("Ustawienia");
        settings.SettingsTitle.ShouldBe("Ustawienia");
        settings.GameFolder.ShouldBe(ViewModelBuilder.SavedGameFolder);
    }

    [Fact]
    public async Task Show_WithNothingFromTheStartWindow_HidesTheUpdateLine()
    {
        bool? statusVisible = await _fixture.Session.Dispatch(
            () =>
            {
                MainWindow window = ShowWith(CreateViewModel());
                try
                {
                    return Task.FromResult(window.FindControl<TextBlock>("UpdateStatusText")?.IsVisible);
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        statusVisible.ShouldBe(false);
    }

    [Fact]
    public async Task Show_WithTheStartWindowsReason_ShowsItInTheUpdateLine()
    {
        (bool? StatusVisible, string? Status) update = await _fixture.Session.Dispatch(
            () =>
            {
                MainWindowViewModel viewModel = CreateViewModel();
                viewModel.ShowUpdateStatus(LongestUpdateReason);
                MainWindow window = ShowWith(viewModel);
                try
                {
                    TextBlock? status = window.FindControl<TextBlock>("UpdateStatusText");
                    return Task.FromResult((status?.IsVisible, status?.Text));
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        update.StatusVisible.ShouldBe(true);
        update.Status.ShouldBe(LongestUpdateReason);
    }

    [Theory]
    [InlineData("UpdatePanel")]
    [InlineData("UpdatePromptText")]
    [InlineData("AcceptUpdateButton")]
    [InlineData("DeclineUpdateButton")]
    public async Task Show_Always_HasNoUpdateQuestion(string controlName)
    {
        // The update installs with no question, in the start window (owner decision of 2026-12-08 on #1679).
        bool found = await _fixture.Session.Dispatch(
            () =>
            {
                MainWindow window = ShowWith(CreateViewModel());
                try
                {
                    return Task.FromResult(window.FindControl<Control>(controlName) is not null);
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        found.ShouldBeFalse();
    }

    [Fact]
    public async Task Show_WithEightInstallsAndAnUpdateLineOnALaptopScreen_StaysInsideTheWorkArea()
    {
        (int Top, double Height, double ScrollRange) shown = await _fixture.Session.Dispatch(
            async () =>
            {
                MainWindowViewModel viewModel = EightInstallsAndAnUpdateLine();
                MainWindow window = ShowWith(viewModel, () => LaptopWorkArea);
                try
                {
                    await WaitForEveryPanel(viewModel);
                    return (window.Position.Y, window.ClientSize.Height, Scroller(window).ScrollBarMaximum.Y);
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        // The panels came after the window was placed, and the content is now taller than the window.
        shown.ScrollRange.ShouldBeGreaterThan(0);
        // A headless window has no title bar, so its client area is its whole frame.
        shown.Top.ShouldBeGreaterThanOrEqualTo(LaptopWorkArea.Y);
        (shown.Top + shown.Height).ShouldBeLessThanOrEqualTo(LaptopWorkArea.Bottom);
    }

    [Theory]
    [InlineData("ChooseGameFolderButton")]
    [InlineData("SearchAgainButton")]
    [InlineData("PlayButton")]
    [InlineData("SettingsButton")]
    public async Task Scroll_WithEightInstallsAndAnUpdateLineOnALaptopScreen_BringsTheButtonOnScreen(string buttonName)
    {
        (double Top, double Bottom, double WindowTop, double WindowBottom) button = await _fixture.Session.Dispatch(
            async () =>
            {
                MainWindowViewModel viewModel = EightInstallsAndAnUpdateLine();
                MainWindow window = ShowWith(viewModel, () => LaptopWorkArea);
                try
                {
                    await WaitForEveryPanel(viewModel);
                    return ScreenEdgesAfterScrollingTo(window, window.FindControl<Button>(buttonName).ShouldNotBeNull());
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        // Inside the work area, and inside the window's visible part, not hidden by the scroller.
        button.Top.ShouldBeGreaterThanOrEqualTo(Math.Max(LaptopWorkArea.Y, button.WindowTop));
        button.Bottom.ShouldBeLessThanOrEqualTo(Math.Min(LaptopWorkArea.Bottom, button.WindowBottom));
    }

    [Theory]
    [InlineData("AllowWholeFolderButton")]
    [InlineData("AllowGameFileOnlyButton")]
    [InlineData("NotNowButton")]
    public async Task Scroll_WhileTheAppAsksAboutTheGameFolderOnALaptopScreen_BringsTheAnswerOnScreen(string buttonName)
    {
        (double Top, double Bottom, double WindowTop, double WindowBottom) button = await _fixture.Session.Dispatch(
            async () =>
            {
                MainWindowViewModel viewModel = CreateViewModel();
                MainWindow window = ShowWith(viewModel, () => LaptopWorkArea);
                try
                {
                    await Settle(viewModel);
                    _ = viewModel.PatchAndPlay.Access.AskAsync(ViewModelBuilder.SavedGameFolder);
                    Dispatcher.UIThread.RunJobs();
                    return ScreenEdgesAfterScrollingTo(window, window.FindControl<Button>(buttonName).ShouldNotBeNull());
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        // Inside the work area, and inside the window's visible part, not hidden by the scroller.
        button.Top.ShouldBeGreaterThanOrEqualTo(Math.Max(LaptopWorkArea.Y, button.WindowTop));
        button.Bottom.ShouldBeLessThanOrEqualTo(Math.Min(LaptopWorkArea.Bottom, button.WindowBottom));
        button.Bottom.ShouldBeGreaterThan(button.Top);
    }

    [Fact]
    public async Task Show_WhileTheAppAsksAboutTheGameFolder_ShowsTheQuestionWithBothNotesAndHidesThemAfterTheAnswer()
    {
        (bool Before, string? Question, string? FolderNote, string? FileNote, bool After) panel = await _fixture.Session.Dispatch(
            async () =>
            {
                MainWindowViewModel viewModel = CreateViewModel();
                MainWindow window = ShowWith(viewModel);
                try
                {
                    await Settle(viewModel);
                    StackPanel asks = window.FindControl<StackPanel>("GameFolderAccessPanel").ShouldNotBeNull();
                    bool before = asks.IsVisible;

                    Task<GameFolderAccessAnswer> answer = viewModel.PatchAndPlay.Access.AskAsync(@"C:\LOTRO");
                    Dispatcher.UIThread.RunJobs();
                    (string?, string?, string?) texts = (
                        window.FindControl<TextBlock>("GameFolderAccessQuestionText")!.Text,
                        window.FindControl<TextBlock>("AllowWholeFolderNote")!.Text,
                        window.FindControl<TextBlock>("AllowGameFileOnlyNote")!.Text);

                    window.FindControl<Button>("NotNowButton")!.Command!.Execute(null);
                    await answer;
                    Dispatcher.UIThread.RunJobs();
                    return (before, texts.Item1, texts.Item2, texts.Item3, asks.IsVisible);
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        // Both costs are on screen before the player picks: the folder opens more, and the file asks again.
        panel.Before.ShouldBeFalse();
        panel.Question.ShouldNotBeNull().ShouldContain(@"C:\LOTRO");
        panel.FolderNote.ShouldNotBeNull().ShouldContain("launcher i deinstalator gry");
        panel.FileNote.ShouldNotBeNull().ShouldContain("trzeba będzie wybrać jeszcze raz");
        panel.After.ShouldBeFalse();
    }

    [Fact]
    public async Task Scroll_WithEightInstallsAndAnUpdateLineOnALaptopScreen_BringsTheLastInstallOnScreen()
    {
        (double Top, double Bottom, double WindowTop, double WindowBottom) lastInstall = await _fixture.Session.Dispatch(
            async () =>
            {
                MainWindowViewModel viewModel = EightInstallsAndAnUpdateLine();
                MainWindow window = ShowWith(viewModel, () => LaptopWorkArea);
                try
                {
                    await WaitForEveryPanel(viewModel);

                    // The list scrolls on its own and keeps a scroll request to itself, so the window
                    // scrolls to the list first.
                    ScreenEdgesAfterScrollingTo(window, window.FindControl<ScrollViewer>("GameFolderCandidatesScroller").ShouldNotBeNull());
                    Button last = window.FindControl<ItemsControl>("GameFolderCandidates").ShouldNotBeNull()
                        .GetVisualDescendants().OfType<Button>()
                        .Last(button => button.DataContext is GameFolderCandidateViewModel);
                    return ScreenEdgesAfterScrollingTo(window, last);
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        lastInstall.Top.ShouldBeGreaterThanOrEqualTo(Math.Max(LaptopWorkArea.Y, lastInstall.WindowTop));
        lastInstall.Bottom.ShouldBeLessThanOrEqualTo(Math.Min(LaptopWorkArea.Bottom, lastInstall.WindowBottom));
    }

    [Fact]
    public async Task Focus_OnAnInstallAboveTheView_ScrollsTheWindowToIt()
    {
        (double Top, double Bottom, double WindowTop, double WindowBottom) firstInstall = await _fixture.Session.Dispatch(
            async () =>
            {
                MainWindowViewModel viewModel = EightInstallsAndAnUpdateLine();
                MainWindow window = ShowWith(viewModel, () => LaptopWorkArea);
                try
                {
                    await WaitForEveryPanel(viewModel);
                    Scroller(window).ScrollToEnd();
                    window.FindControl<ScrollViewer>("GameFolderCandidatesScroller").ShouldNotBeNull().ScrollToEnd();
                    Dispatcher.UIThread.RunJobs();

                    Button first = window.FindControl<ItemsControl>("GameFolderCandidates").ShouldNotBeNull()
                        .GetVisualDescendants().OfType<Button>()
                        .First(button => button.DataContext is GameFolderCandidateViewModel);
                    // Both scrollers react to the focus, so the window scrolls too, not only the list.
                    first.Focus(NavigationMethod.Tab);
                    Dispatcher.UIThread.RunJobs();
                    return ScreenEdges(window, first);
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        firstInstall.Top.ShouldBeGreaterThanOrEqualTo(Math.Max(LaptopWorkArea.Y, firstInstall.WindowTop));
        firstInstall.Bottom.ShouldBeLessThanOrEqualTo(Math.Min(LaptopWorkArea.Bottom, firstInstall.WindowBottom));
    }

    [Fact]
    public async Task Show_WithASavedGameAndNoOfferOnALaptopScreen_KeepsItsHeightWithNoScrollBar()
    {
        (double Unlimited, double OnTheLaptop, double ScrollRange, Size Content, Size Viewport, Size Client) heights =
            await _fixture.Session.Dispatch(
            async () =>
            {
                double unlimitedHeight;
                MainWindowViewModel unlimitedViewModel = CreateViewModel();
                MainWindow unlimited = ShowWith(unlimitedViewModel, () => null);
                try
                {
                    await Settle(unlimitedViewModel);
                    unlimitedHeight = unlimited.ClientSize.Height;
                }
                finally
                {
                    unlimited.Close();
                }

                MainWindowViewModel viewModel = CreateViewModel();
                MainWindow window = ShowWith(viewModel, () => LaptopWorkArea);
                try
                {
                    await Settle(viewModel);
                    ScrollViewer scroller = Scroller(window);
                    return (unlimitedHeight, window.ClientSize.Height, scroller.ScrollBarMaximum.Y, scroller.Extent, scroller.Viewport, window.ClientSize);
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        heights.OnTheLaptop.ShouldBe(heights.Unlimited);
        heights.ScrollRange.ShouldBe(0);
        // The scroller adds no padding and keeps no room for a scroll bar, so the content fills the window as before.
        heights.Content.Height.ShouldBe(heights.Client.Height);
        heights.Viewport.Width.ShouldBe(heights.Client.Width);
    }

    [Fact]
    public async Task ScalingChange_OnALaptopScreen_LimitsTheHeightInTheNewUnitsAndMovesTheWindowBackIn()
    {
        (int Top, double Height) shown = await _fixture.Session.Dispatch(
            async () =>
            {
                MainWindowViewModel viewModel = EightInstallsAndAnUpdateLine();
                MainWindow window = ShowWith(viewModel, () => LaptopWorkArea);
                try
                {
                    await WaitForEveryPanel(viewModel);
                    window.Position = new PixelPoint(window.Position.X, 200);
                    Dispatcher.UIThread.RunJobs();

                    window.SetRenderScaling(1.5);
                    Dispatcher.UIThread.RunJobs();
                    return (window.Position.Y, window.ClientSize.Height);
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        // 690 pixels at 150% are 460 units: the window fills the work area from its top.
        shown.Height.ShouldBe(460, 0.001);
        shown.Top.ShouldBe(LaptopWorkArea.Y);
    }

    [Fact]
    public async Task Grow_AfterAMoveToAnotherScreen_FitsTheWorkAreaOfTheNewScreen()
    {
        PixelRect workArea = LaptopWorkArea;
        PixelRect lowerScreen = new(0, LaptopWorkArea.Bottom, 1920, 690);
        using ManualResetEventSlim searchEnds = new();

        (int Top, double Height) shown = await _fixture.Session.Dispatch(
            async () =>
            {
                MainWindowViewModel viewModel = EightInstallsFoundWhen(searchEnds);
                MainWindow window = ShowWith(viewModel, () => workArea);
                try
                {
                    // Moved low on a second screen under the first one. A move alone never resizes the window.
                    workArea = lowerScreen;
                    window.Position = new PixelPoint(window.Position.X, lowerScreen.Y + 150);
                    Dispatcher.UIThread.RunJobs();

                    searchEnds.Set();
                    await WaitForEveryPanel(viewModel);
                    return (window.Position.Y, window.ClientSize.Height);
                }
                finally
                {
                    searchEnds.Set();
                    window.Close();
                }
            },
            CancellationToken.None);

        shown.Top.ShouldBeGreaterThanOrEqualTo(lowerScreen.Y);
        (shown.Top + shown.Height).ShouldBeLessThanOrEqualTo(lowerScreen.Bottom);
    }

    [Fact]
    public async Task Move_ToASmallerScreen_LimitsTheHeightToTheNewWorkArea()
    {
        PixelRect workArea = new(0, 0, 1920, 1280);
        (int Top, double Height) shown = await _fixture.Session.Dispatch(
            async () =>
            {
                MainWindowViewModel viewModel = EightInstallsAndAnUpdateLine();
                MainWindow window = ShowWith(viewModel, () => workArea);
                try
                {
                    await WaitForEveryPanel(viewModel);

                    workArea = LaptopWorkArea;
                    window.Position = new PixelPoint(window.Position.X, 100);
                    Dispatcher.UIThread.RunJobs();
                    return (window.Position.Y, window.ClientSize.Height);
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        shown.Top.ShouldBeGreaterThanOrEqualTo(LaptopWorkArea.Y);
        (shown.Top + shown.Height).ShouldBeLessThanOrEqualTo(LaptopWorkArea.Bottom);
    }

    [Fact]
    public async Task Grow_FromTheTopOfTheWorkArea_StaysWithinTheLimitSetWhenTheWindowOpened()
    {
        (int Top, double Height, PixelRect WorkArea) shown = await _fixture.Session.Dispatch(
            async () =>
            {
                MainWindowViewModel viewModel = EightInstallsAndAnUpdateLine();
                PixelRect? workArea = null;
                MainWindow? window = null;
                window = new MainWindow
                {
                    DataContext = viewModel,
                    // The window opens at the top of this work area, so growing never moves it, and only the
                    // limit set when it opened keeps it inside.
                    WorkAreaSource = () => workArea ??= new PixelRect(0, window!.Position.Y, 1920, 690)
                };
                window.Show();
                Dispatcher.UIThread.RunJobs();
                try
                {
                    await WaitForEveryPanel(viewModel);
                    return (
                        window.Position.Y,
                        window.ClientSize.Height,
                        workArea ?? throw new InvalidOperationException("The window never asked for its work area."));
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        shown.Top.ShouldBeGreaterThanOrEqualTo(shown.WorkArea.Y);
        (shown.Top + shown.Height).ShouldBeLessThanOrEqualTo(shown.WorkArea.Bottom);
    }

    [Fact]
    public async Task Grow_WhileMinimized_LeavesTheWindowWhereItIs()
    {
        using ManualResetEventSlim searchEnds = new();
        (int Top, double Height) shown = await _fixture.Session.Dispatch(
            async () =>
            {
                MainWindowViewModel viewModel = EightInstallsFoundWhen(searchEnds);
                MainWindow window = ShowWith(viewModel, () => LaptopWorkArea);
                try
                {
                    window.Position = new PixelPoint(window.Position.X, 150);
                    window.WindowState = WindowState.Minimized;
                    Dispatcher.UIThread.RunJobs();

                    searchEnds.Set();
                    await WaitForEveryPanel(viewModel);
                    return (window.Position.Y, window.ClientSize.Height);
                }
                finally
                {
                    searchEnds.Set();
                    window.Close();
                }
            },
            CancellationToken.None);

        // The grown window reaches below the work area. It is fitted when it is restored, not before.
        (150 + shown.Height).ShouldBeGreaterThan(LaptopWorkArea.Bottom);
        shown.Top.ShouldBe(150);
    }

    [Fact]
    public async Task Restore_AfterAGrowthWhileMinimized_MovesTheWindowBackIntoTheWorkArea()
    {
        using ManualResetEventSlim searchEnds = new();
        (int Top, double Height) shown = await _fixture.Session.Dispatch(
            async () =>
            {
                MainWindowViewModel viewModel = EightInstallsFoundWhen(searchEnds);
                MainWindow window = ShowWith(viewModel, () => LaptopWorkArea);

                // Windows reports a restore as a resize first, and as the new state right after it, before any
                // posted job runs.
                EventHandler<WindowResizedEventArgs> restore = (_, _) =>
                    Dispatcher.UIThread.Post(() => window.WindowState = WindowState.Normal, DispatcherPriority.Send);
                try
                {
                    window.Position = new PixelPoint(window.Position.X, 150);
                    window.WindowState = WindowState.Minimized;
                    Dispatcher.UIThread.RunJobs();

                    window.Resized += restore;
                    searchEnds.Set();
                    await WaitForEveryPanel(viewModel);
                    return (window.Position.Y, window.ClientSize.Height);
                }
                finally
                {
                    searchEnds.Set();
                    window.Resized -= restore;
                    window.Close();
                }
            },
            CancellationToken.None);

        // At its old top of 150 the grown window would reach below the work area.
        (150 + shown.Height).ShouldBeGreaterThan(LaptopWorkArea.Bottom);
        shown.Top.ShouldBeGreaterThanOrEqualTo(LaptopWorkArea.Y);
        (shown.Top + shown.Height).ShouldBeLessThanOrEqualTo(LaptopWorkArea.Bottom);
    }

    [Fact]
    public async Task ClickGraj_WhileTheTranslationIsWritten_ShowsThePercentAndMovesTheBarToHundred()
    {
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        TaskCompletionSource<IProgress<OperationProgress>?> handedOver = new(TaskCreationOptions.RunContinuationsAsynchronously);
        TaskCompletionSource<Result<GameLaunchingResponse>> launch = new(TaskCreationOptions.RunContinuationsAsynchronously);
        builder.LaunchHandler.Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>())
            .Returns(call =>
            {
                handedOver.TrySetResult(call.Arg<GameLaunchingCommand>().Progress);
                return new ValueTask<Result<GameLaunchingResponse>>(launch.Task);
            });

        WriteSnapshot run = await _fixture.Session.Dispatch(
            async () =>
            {
                MainWindowViewModel viewModel = builder.MainWindow();
                MainWindow window = ShowWith(viewModel);
                try
                {
                    await viewModel.GameFolder.StartAsync();
                    Dispatcher.UIThread.RunJobs();
                    Button playButton = window.FindControl<Button>("PlayButton").ShouldNotBeNull();
                    ProgressBar bar = window.FindControl<ProgressBar>("PatchProgressBar").ShouldNotBeNull();
                    TextBlock percent = window.FindControl<TextBlock>("ProgressText").ShouldNotBeNull();
                    TextBlock status = window.FindControl<TextBlock>("StatusText").ShouldNotBeNull();

                    playButton.Command.ShouldNotBeNull().Execute(playButton.CommandParameter);
                    await WaitUntil(() => handedOver.Task.IsCompleted);
                    IProgress<OperationProgress> progress = (await handedOver.Task).ShouldNotBeNull();

                    // The patcher reports every 1000 rows through the progress the launch command carries.
                    progress.Report(new OperationProgress(600, 1000));
                    Dispatcher.UIThread.RunJobs();
                    bool playEnabledDuring = playButton.IsEffectivelyEnabled;
                    string? statusDuring = status.Text;
                    double barDuring = bar.Value;
                    bool percentShownDuring = !bar.IsIndeterminate && percent.IsVisible;
                    string? percentTextDuring = percent.Text;

                    launch.SetResult(Result.Success(new GameLaunchingResponse(null, false, 0, TranslationsApplied: true, AppliedCount: 900)));
                    await WaitUntil(() => !viewModel.PatchAndPlay.IsRunning);
                    Dispatcher.UIThread.RunJobs();

                    return new WriteSnapshot(
                        playEnabledDuring,
                        statusDuring,
                        barDuring,
                        percentShownDuring,
                        percentTextDuring,
                        bar.Value,
                        status.Text,
                        playButton.IsEffectivelyEnabled);
                }
                finally
                {
                    launch.TrySetResult(Result.Success(new GameLaunchingResponse(null, false, 0)));
                    await WaitUntil(() => !builder.Gate.IsBusy);
                    window.Close();
                }
            },
            CancellationToken.None);

        run.PlayEnabledDuring.ShouldBeFalse();
        run.StatusDuring.ShouldBe("Sprawdzam spolszczenie i uruchamiam grę…");
        run.BarDuring.ShouldBe(60);
        run.PercentShownDuring.ShouldBeTrue();
        run.PercentTextDuring.ShouldBe("60%");
        run.BarAfter.ShouldBe(100);
        run.StatusAfter.ShouldBe("Spolszczenie nałożone. Uruchomiono launcher gry.");
        run.EnabledAfter.ShouldBeTrue();
    }

    [Fact]
    public async Task ClickGraj_WhileTheLaunchRuns_ShowsItsStepWithAMovingBarAndEndsWithTheLaunchOutcome()
    {
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        TaskCompletionSource<Result<GameLaunchingResponse>> launch = new(TaskCreationOptions.RunContinuationsAsynchronously);
        builder.LaunchHandler.Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>())
            .Returns(_ => new ValueTask<Result<GameLaunchingResponse>>(launch.Task));

        PlayRunSnapshot run = await _fixture.Session.Dispatch(
            async () =>
            {
                MainWindowViewModel viewModel = builder.MainWindow();
                MainWindow window = ShowWith(viewModel);
                try
                {
                    await viewModel.GameFolder.StartAsync();
                    Dispatcher.UIThread.RunJobs();
                    Button playButton = window.FindControl<Button>("PlayButton").ShouldNotBeNull();
                    ProgressBar bar = window.FindControl<ProgressBar>("PatchProgressBar").ShouldNotBeNull();
                    TextBlock percent = window.FindControl<TextBlock>("ProgressText").ShouldNotBeNull();
                    TextBlock status = window.FindControl<TextBlock>("StatusText").ShouldNotBeNull();

                    playButton.Command.ShouldNotBeNull().Execute(playButton.CommandParameter);
                    await WaitUntil(() => builder.LaunchHandler.ReceivedCalls().Any());
                    Dispatcher.UIThread.RunJobs();
                    string? statusDuring = status.Text;
                    bool indeterminateDuring = bar.IsIndeterminate;
                    bool percentVisibleDuring = percent.IsVisible;
                    bool playEnabledDuring = playButton.IsEffectivelyEnabled;

                    launch.SetResult(Result.Success(new GameLaunchingResponse(null, false, 0, TranslationsApplied: true, AppliedCount: 10)));
                    await WaitUntil(() => !viewModel.PatchAndPlay.IsRunning);
                    Dispatcher.UIThread.RunJobs();

                    return new PlayRunSnapshot(
                        statusDuring,
                        indeterminateDuring,
                        percentVisibleDuring,
                        playEnabledDuring,
                        status.Text,
                        bar.Value);
                }
                finally
                {
                    launch.TrySetResult(Result.Success(new GameLaunchingResponse(null, false, 0)));
                    await WaitUntil(() => !builder.Gate.IsBusy);
                    window.Close();
                }
            },
            CancellationToken.None);

        run.StatusDuring.ShouldBe("Sprawdzam spolszczenie i uruchamiam grę…");
        run.IndeterminateDuring.ShouldBeTrue();
        run.PercentVisibleDuring.ShouldBeFalse();
        run.PlayEnabledDuring.ShouldBeFalse();
        run.StatusAfter.ShouldBe("Spolszczenie nałożone. Uruchomiono launcher gry.");
        run.BarAfter.ShouldBe(100);
    }

    [Fact]
    public async Task Show_WhenAnotherOperationTakesTheGateLater_GreysOutGrajUntilItEnds()
    {
        (bool During, bool After) button = await _fixture.Session.Dispatch(
            async () =>
            {
                ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
                MainWindowViewModel viewModel = builder.MainWindow();
                MainWindow window = ShowWith(viewModel);
                try
                {
                    await viewModel.GameFolder.StartAsync();
                    Dispatcher.UIThread.RunJobs();
                    Button playButton = window.FindControl<Button>("PlayButton").ShouldNotBeNull();

                    // An update takes the gate after the window is on screen.
                    builder.Gate.TryEnter();
                    Dispatcher.UIThread.RunJobs();
                    bool during = playButton.IsEffectivelyEnabled;

                    builder.Gate.Exit();
                    Dispatcher.UIThread.RunJobs();
                    return (during, playButton.IsEffectivelyEnabled);
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        button.During.ShouldBeFalse();
        button.After.ShouldBeTrue();
    }

    [Fact]
    public async Task ClickGraj_WhileTheDownloadRuns_MovesTheBarWithNoPercent()
    {
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        TaskCompletionSource<Result<TranslationFileSyncResponse>> download = new(TaskCreationOptions.RunContinuationsAsynchronously);
        builder.SyncHandler.Handle(Arg.Any<SyncTranslationFileCommand>(), Arg.Any<CancellationToken>())
            .Returns(_ => new ValueTask<Result<TranslationFileSyncResponse>>(download.Task));

        DownloadSnapshot run = await _fixture.Session.Dispatch(
            async () =>
            {
                MainWindowViewModel viewModel = builder.MainWindow();
                MainWindow window = ShowWith(viewModel);
                try
                {
                    await viewModel.GameFolder.StartAsync();
                    Dispatcher.UIThread.RunJobs();
                    Button playButton = window.FindControl<Button>("PlayButton").ShouldNotBeNull();
                    ProgressBar bar = window.FindControl<ProgressBar>("PatchProgressBar").ShouldNotBeNull();
                    TextBlock percent = window.FindControl<TextBlock>("ProgressText").ShouldNotBeNull();

                    playButton.Command.ShouldNotBeNull().Execute(playButton.CommandParameter);
                    await WaitUntil(() => bar.IsIndeterminate);
                    bool indeterminateDuring = bar.IsIndeterminate;
                    bool percentVisibleDuring = percent.IsVisible;
                    string? statusDuring = window.FindControl<TextBlock>("StatusText")?.Text;

                    download.SetResult(Result.Success(new TranslationFileSyncResponse(TranslationFileSyncOutcome.Updated, null)));
                    await WaitUntil(() => !viewModel.PatchAndPlay.IsRunning);
                    Dispatcher.UIThread.RunJobs();

                    return new DownloadSnapshot(indeterminateDuring, percentVisibleDuring, statusDuring, bar.IsIndeterminate, percent.IsVisible);
                }
                finally
                {
                    download.TrySetResult(Result.Success(new TranslationFileSyncResponse(TranslationFileSyncOutcome.UpToDate, null)));
                    await WaitUntil(() => !builder.Gate.IsBusy);
                    window.Close();
                }
            },
            CancellationToken.None);

        run.IndeterminateDuring.ShouldBeTrue();
        run.PercentVisibleDuring.ShouldBeFalse();
        run.StatusDuring.ShouldBe("Sprawdzam spolszczenie i uruchamiam grę…");
        run.IndeterminateAfter.ShouldBeFalse();
        run.PercentVisibleAfter.ShouldBeTrue();
    }

    [Fact]
    public async Task Close_WhileARunGoes_IsRefusedWithAPolishLineAndWorksAfterIt()
    {
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        TaskCompletionSource<Result<GameLaunchingResponse>> launch = new(TaskCreationOptions.RunContinuationsAsynchronously);
        builder.LaunchHandler.Handle(Arg.Any<GameLaunchingCommand>(), Arg.Any<CancellationToken>())
            .Returns(_ => new ValueTask<Result<GameLaunchingResponse>>(launch.Task));

        CloseSnapshot close = await _fixture.Session.Dispatch(
            async () =>
            {
                MainWindowViewModel viewModel = builder.MainWindow();
                MainWindow window = ShowWith(viewModel);
                bool closed = false;
                window.Closed += (_, _) => closed = true;
                try
                {
                    await viewModel.GameFolder.StartAsync();
                    Dispatcher.UIThread.RunJobs();
                    _ = viewModel.PatchAndPlay.PlayAsync();
                    await WaitUntil(() => builder.LaunchHandler.ReceivedCalls().Any());

                    window.Close();
                    Dispatcher.UIThread.RunJobs();
                    bool openAfterRefusedClose = !closed;
                    string? status = window.FindControl<TextBlock>("StatusText")?.Text;

                    launch.SetResult(Result.Success(new GameLaunchingResponse(null, false, 0)));
                    await WaitUntil(() => !viewModel.PatchAndPlay.IsRunning);
                    window.Close();
                    Dispatcher.UIThread.RunJobs();

                    return new CloseSnapshot(openAfterRefusedClose, status, closed);
                }
                finally
                {
                    launch.TrySetResult(Result.Success(new GameLaunchingResponse(null, false, 0)));
                    await WaitUntil(() => !builder.Gate.IsBusy);
                    window.Close();
                }
            },
            CancellationToken.None);

        close.OpenAfterRefusedClose.ShouldBeTrue();
        close.Status.ShouldBe("Poczekaj, aż ta operacja się skończy. Potem zamknij okno.");
        close.ClosedAfterTheRun.ShouldBeTrue();
    }

    [Theory]
    [InlineData(WindowCloseReason.WindowClosing)]
    [InlineData(WindowCloseReason.ApplicationShutdown)]
    [InlineData(WindowCloseReason.OSShutdown)]
    public async Task Close_DuringTheDownload_ClosesTheWindowAtOnceWhateverTheReason(WindowCloseReason reason)
    {
        // Arrange: a log-off and the Restart Manager close as an application shutdown (#1381).
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame().DownloadingUntilCancelled();

        // Act
        bool closedAtOnce = await _fixture.Session.Dispatch(
            async () =>
            {
                MainWindowViewModel viewModel = builder.MainWindow();
                MainWindow window = ShowWith(viewModel);
                bool closed = false;
                window.Closed += (_, _) => closed = true;
                try
                {
                    await viewModel.GameFolder.StartAsync();
                    Dispatcher.UIThread.RunJobs();
                    _ = viewModel.PatchAndPlay.PlayAsync();
                    await WaitUntil(() => builder.SyncHandler.ReceivedCalls().Any());

                    PlayersClose.Request(window, reason);
                    return closed;
                }
                finally
                {
                    await WaitUntil(() => !builder.Gate.IsBusy);
                    window.Close();
                }
            },
            CancellationToken.None);

        // Assert
        closedAtOnce.ShouldBeTrue();
    }

    [Fact]
    public async Task Show_TheFolderSearchFaultsOutsideItsCatch_WritesTheExceptionToTheLog()
    {
        // Arrange: the window does not await the folder search it starts, so only Forget can log its fault (#1672).
        ViewModelBuilder builder = new();
        using CapturingLoggerFactory loggerFactory = new();
        builder.GameFolderLogger = new Logger<GameFolderViewModel>(loggerFactory);
        List<InvalidOperationException> thrown = [];

        // Act
        CapturingLoggerFactory.LogEntry[] logged = await _fixture.Session.Dispatch(
            () =>
            {
                MainWindowViewModel viewModel = builder.MainWindow();
                viewModel.GameFolder.PropertyChanged += (_, _) =>
                {
                    InvalidOperationException bug = new("a bug in a binding");
                    thrown.Add(bug);
                    throw bug;
                };
                MainWindow window = ShowWith(viewModel);
                try
                {
                    return loggerFactory.Entries.Where(entry => entry.Exception == thrown[^1]).ToArray();
                }
                finally
                {
                    window.Close();
                }
            },
            CancellationToken.None);

        // Assert: the search's catch shows the folder button, which throws again and ends the task.
        logged.ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Error);
    }

    public MainWindowTests(HeadlessSessionFixture fixture)
    {
        _fixture = fixture;
    }

    private static MainWindowViewModel CreateViewModel() => ViewModelBuilder.WithASavedGame().MainWindow();

    /// <summary>
    /// The tallest case (#1463): the list of found copies and the longest update line at once, with the report a failed
    /// install offers next to it (#1723).
    /// </summary>
    private static MainWindowViewModel EightInstallsAndAnUpdateLine()
    {
        MainWindowViewModel viewModel = new ViewModelBuilder().Locating(EightInstalls()).MainWindow();
        viewModel.ShowUpdateStatus(
            LongestUpdateReason,
            new ErrorReportFailure("update the app", "AppUpdate.InstallerFailed", "The installer ended with exit code 5. Version 0.3.0 was not installed."),
            ErrorReportLog.Installer);
        return viewModel;
    }

    /// <summary>
    /// The list of found copies arrives only once the test sets <paramref name="searchEnds"/>, so the
    /// window grows after it was placed. The search runs on the thread pool, where the wait blocks nothing.
    /// </summary>
    private static MainWindowViewModel EightInstallsFoundWhen(ManualResetEventSlim searchEnds)
    {
        DatFileLocation[] installs = EightInstalls();
        ViewModelBuilder builder = new ViewModelBuilder().Locating(installs);
        builder.Locator.LocateAll(Arg.Any<Action<string>?>()).Returns(_ =>
        {
            searchEnds.Wait(TimeSpan.FromSeconds(10));
            return Result.Success<IReadOnlyList<DatFileLocation>>(installs);
        });
        return builder.MainWindow();
    }

    private static DatFileLocation[] EightInstalls() =>
        Enumerable.Range(1, 8)
            .Select(copy => ViewModelBuilder.Location(ViewModelBuilder.Rooted($"Kopia{copy}", "LOTRO"), DatFileSource.DiskScan))
            .ToArray();

    /// <summary>With no work area the window keeps the headless platform's one fixed screen.</summary>
    private static MainWindow ShowWith(MainWindowViewModel viewModel, Func<PixelRect?>? workArea = null)
    {
        MainWindow window = new() { DataContext = viewModel, WorkAreaSource = workArea };
        window.Show();
        Dispatcher.UIThread.RunJobs();
        return window;
    }

    private static async Task WaitForEveryPanel(MainWindowViewModel viewModel)
    {
        await WaitUntil(() => viewModel.GameFolder.IsCandidateListVisible);
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>The first-run search has ended, so the window has its everyday height.</summary>
    private static async Task Settle(MainWindowViewModel viewModel)
    {
        await viewModel.GameFolder.StartAsync();
        Dispatcher.UIThread.RunJobs();
    }

    /// <summary>A missing scroller fails the test at its first use.</summary>
    private static ScrollViewer Scroller(MainWindow window) => window.FindControl<ScrollViewer>("WindowScroller")!;

    private static (double Top, double Bottom, double WindowTop, double WindowBottom) ScreenEdgesAfterScrollingTo(
        MainWindow window, Control control)
    {
        control.BringIntoView();
        Dispatcher.UIThread.RunJobs();
        return ScreenEdges(window, control);
    }

    /// <summary>
    /// The control's edges and the window's visible part, on screen. On the headless platform the scaling is 1
    /// and there is no title bar, so window units are screen pixels.
    /// </summary>
    private static (double Top, double Bottom, double WindowTop, double WindowBottom) ScreenEdges(MainWindow window, Control control)
    {
        Point topLeft = control.TranslatePoint(new Point(0, 0), window)!.Value;
        double top = window.Position.Y + topLeft.Y;
        return (top, top + control.Bounds.Height, window.Position.Y, window.Position.Y + window.ClientSize.Height);
    }

    private static async Task WaitUntil(Func<bool> condition)
    {
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);
        while (!condition() && DateTime.UtcNow < deadline)
        {
            await Task.Delay(TimeSpan.FromMilliseconds(20));
            Dispatcher.UIThread.RunJobs();
        }
    }

    private sealed record WriteSnapshot(
        bool PlayEnabledDuring,
        string? StatusDuring,
        double BarDuring,
        bool PercentShownDuring,
        string? PercentTextDuring,
        double BarAfter,
        string? StatusAfter,
        bool EnabledAfter);

    private sealed record DownloadSnapshot(
        bool IndeterminateDuring,
        bool PercentVisibleDuring,
        string? StatusDuring,
        bool IndeterminateAfter,
        bool PercentVisibleAfter);

    private sealed record PlayRunSnapshot(
        string? StatusDuring,
        bool IndeterminateDuring,
        bool PercentVisibleDuring,
        bool PlayEnabledDuring,
        string? StatusAfter,
        double BarAfter);

    private sealed record CloseSnapshot(bool OpenAfterRefusedClose, string? Status, bool ClosedAfterTheRun);
}

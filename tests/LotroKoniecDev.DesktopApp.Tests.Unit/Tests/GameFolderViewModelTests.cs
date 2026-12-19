using LotroKoniecDev.DesktopApp.Presentation.Settings;
using LotroKoniecDev.DesktopApp.Presentation.ViewModels;
using LotroKoniecDev.DesktopApp.Tests.Unit.Shared;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Domain.Models;
using LotroKoniecDev.Primitives.Enums;
using LotroKoniecDev.Tests.Shared;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.DesktopApp.Tests.Unit.Tests;

/// <summary>
/// The first run (#43) and the guard ADR-0069 §2 leaves: a folder from outside the allow-list is
/// never used until the player confirms it or picks it.
/// </summary>
public sealed class GameFolderViewModelTests
{
    private static readonly string KnownFolder = ViewModelBuilder.Rooted("Program Files (x86)", "StandingStoneGames", "LOTRO");
    private static readonly string ScannedFolder = ViewModelBuilder.Rooted("Gry", "LOTRO");
    private static readonly string PickedFolder = ViewModelBuilder.Rooted("Moje gry", "LOTRO");

    private readonly ViewModelBuilder _builder = new();

    [Fact]
    public async Task StartAsync_WithASavedFolderThatHoldsTheGame_HidesThePanelAndDoesNotSearch()
    {
        // Arrange
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        GameFolderViewModel viewModel = builder.GameFolder();

        // Act
        await viewModel.StartAsync();

        // Assert: a full search can walk every drive, so it must not run when nothing needs it.
        viewModel.IsPanelVisible.ShouldBeFalse();
        builder.Locator.DidNotReceive().LocateAll(Arg.Any<Action<string>?>());
    }

    [Theory]
    [InlineData(DatFileSource.StandingStoneGames)]
    [InlineData(DatFileSource.Steam)]
    [InlineData(DatFileSource.Registry)]
    public async Task StartAsync_WithOneKnownInstall_SavesItWithoutAQuestion(DatFileSource source)
    {
        // Arrange
        GameFolderViewModel viewModel = _builder.Locating(ViewModelBuilder.Location(KnownFolder, source)).GameFolder();

        // Act
        await viewModel.StartAsync();

        // Assert
        viewModel.IsPanelVisible.ShouldBeFalse();
        _builder.Store.Current.GameFolder.ShouldBe(KnownFolder);
        _builder.SettingsFile.Contents.ShouldNotBeNull().ShouldContain("gameFolder");
    }

    [Theory]
    [InlineData(DatFileSource.DiskScan)]
    [InlineData(DatFileSource.LocalFallback)]
    [InlineData((DatFileSource)99)]
    public async Task StartAsync_WithOneFolderOutsideTheAllowList_AsksBeforeUsingIt(DatFileSource source)
    {
        // Arrange
        GameFolderViewModel viewModel = _builder.Locating(ViewModelBuilder.Location(ScannedFolder, source)).GameFolder();

        // Act
        await viewModel.StartAsync();

        // Assert
        viewModel.IsPanelVisible.ShouldBeTrue();
        viewModel.IsQuestionVisible.ShouldBeTrue();
        viewModel.PromptText.ShouldBe(GameFolderTexts.FoundOne(ScannedFolder, source, needsConfirmation: true));
        viewModel.PromptText.ShouldNotBeNull().ShouldContain(GameFolderTexts.Unchecked);
        _builder.Store.Current.GameFolder.ShouldBeNull();
        _builder.SettingsFile.Contents.ShouldBeNull();
    }

    [Fact]
    public async Task Confirm_AfterTheQuestion_SavesTheFolderAndHidesThePanel()
    {
        // Arrange
        GameFolderViewModel viewModel = _builder.Locating(ViewModelBuilder.Location(ScannedFolder, DatFileSource.DiskScan)).GameFolder();
        await viewModel.StartAsync();

        // Act
        viewModel.ConfirmCommand.Execute(null);

        // Assert
        viewModel.IsPanelVisible.ShouldBeFalse();
        _builder.Store.Current.GameFolder.ShouldBe(ScannedFolder);
    }

    [Fact]
    public async Task Decline_AfterTheQuestion_SavesNothingAndAsksForTheFolder()
    {
        // Arrange
        GameFolderViewModel viewModel = _builder.Locating(ViewModelBuilder.Location(ScannedFolder, DatFileSource.DiskScan)).GameFolder();
        await viewModel.StartAsync();

        // Act
        viewModel.DeclineCommand.Execute(null);

        // Assert
        viewModel.IsPanelVisible.ShouldBeTrue();
        viewModel.IsQuestionVisible.ShouldBeFalse();
        viewModel.PromptText.ShouldBe(GameFolderTexts.ChooseByHand);
        viewModel.ConfirmCommand.CanExecute(null).ShouldBeFalse();
        _builder.SettingsFile.Contents.ShouldBeNull();
    }

    [Fact]
    public async Task StartAsync_WithSeveralInstalls_ListsThemAndWarnsOnlyWhereTheGuardAsks()
    {
        // Arrange
        GameFolderViewModel viewModel = _builder.Locating(
            ViewModelBuilder.Location(KnownFolder, DatFileSource.StandingStoneGames),
            ViewModelBuilder.Location(ScannedFolder, DatFileSource.DiskScan)).GameFolder();

        // Act
        await viewModel.StartAsync();

        // Assert: even a known install waits for the player when there is a choice.
        viewModel.PromptText.ShouldBe(GameFolderTexts.SeveralFound);
        viewModel.IsCandidateListVisible.ShouldBeTrue();
        viewModel.Candidates.Select(candidate => (candidate.Folder, candidate.HasWarning)).ShouldBe(
        [
            (KnownFolder, false),
            (ScannedFolder, true)
        ]);
        viewModel.Candidates[1].Warning.ShouldBe(GameFolderTexts.CandidateWarning);
        _builder.SettingsFile.Contents.ShouldBeNull();
    }

    [Fact]
    public async Task ChooseCommand_OnAListedInstall_SavesItsFolder()
    {
        // Arrange
        GameFolderViewModel viewModel = _builder.Locating(
            ViewModelBuilder.Location(KnownFolder, DatFileSource.StandingStoneGames),
            ViewModelBuilder.Location(ScannedFolder, DatFileSource.DiskScan)).GameFolder();
        await viewModel.StartAsync();

        // Act: picking an entry from the list is the player's confirmation (ADR-0069 §2).
        viewModel.Candidates[1].ChooseCommand.Execute(null);

        // Assert
        viewModel.IsPanelVisible.ShouldBeFalse();
        _builder.Store.Current.GameFolder.ShouldBe(ScannedFolder);
    }

    [Fact]
    public async Task StartAsync_WithNoInstallFound_AsksForTheFolder()
    {
        // Arrange
        GameFolderViewModel viewModel = _builder.GameFolder();

        // Act
        await viewModel.StartAsync();

        // Assert
        viewModel.IsPanelVisible.ShouldBeTrue();
        viewModel.PromptText.ShouldBe(GameFolderTexts.NotFound);
        viewModel.IsQuestionVisible.ShouldBeFalse();
        viewModel.IsCandidateListVisible.ShouldBeFalse();
    }

    [Fact]
    public async Task StartAsync_WhenTheSearchThrows_AsksForTheFolder()
    {
        // Arrange
        _builder.Locator.LocateAll(Arg.Any<Action<string>?>()).Returns(_ => throw new InvalidOperationException("bug"));
        GameFolderViewModel viewModel = _builder.GameFolder();

        // Act
        await viewModel.StartAsync();

        // Assert
        viewModel.PromptText.ShouldBe(GameFolderTexts.NotFound);
        viewModel.ChooseFolderCommand.CanExecute(null).ShouldBeTrue();
    }

    [Theory]
    [InlineData(DatFileSource.StandingStoneGames, false)]
    [InlineData(DatFileSource.DiskScan, true)]
    public async Task StartAsync_WithALostFolderAndOneInstall_AsksBeforeReplacingIt(DatFileSource source, bool needsConfirmation)
    {
        // Arrange: a drive that is only missing for a while must not lose the player's folder.
        _builder.SettingsFile.Contents = ViewModelBuilder.SettingsJson(PickedFolder);
        string before = _builder.SettingsFile.Contents;
        GameFolderViewModel viewModel = _builder.Locating(ViewModelBuilder.Location(ScannedFolder, source)).GameFolder();

        // Act
        await viewModel.StartAsync();

        // Assert
        viewModel.IsQuestionVisible.ShouldBeTrue();
        viewModel.PromptText.ShouldBe(GameFolderTexts.FoundInstead(PickedFolder, ScannedFolder, source, needsConfirmation));
        _builder.SettingsFile.Contents.ShouldBe(before);
    }

    [Fact]
    public async Task StartAsync_WithALostFolderAndSeveralInstalls_NamesTheLostFolderAboveTheList()
    {
        // Arrange
        _builder.SettingsFile.Contents = ViewModelBuilder.SettingsJson(PickedFolder);
        GameFolderViewModel viewModel = _builder.Locating(
            ViewModelBuilder.Location(KnownFolder, DatFileSource.StandingStoneGames),
            ViewModelBuilder.Location(ScannedFolder, DatFileSource.DiskScan)).GameFolder();

        // Act
        await viewModel.StartAsync();

        // Assert
        viewModel.PromptText.ShouldBe(GameFolderTexts.SeveralFoundInstead(PickedFolder));
        viewModel.Candidates.Count.ShouldBe(2);
    }

    [Fact]
    public async Task StartAsync_WithALostFolderAndNoInstall_NamesTheLostFolder()
    {
        // Arrange
        _builder.SettingsFile.Contents = ViewModelBuilder.SettingsJson(PickedFolder);
        GameFolderViewModel viewModel = _builder.GameFolder();

        // Act
        await viewModel.StartAsync();

        // Assert
        viewModel.PromptText.ShouldBe(GameFolderTexts.LostAndNotFound(PickedFolder));
        _builder.Store.Current.GameFolder.ShouldBe(PickedFolder);
    }

    [Fact]
    public async Task Decline_WithALostFolder_LeavesTheSavedFolderInTheFile()
    {
        // Arrange
        _builder.SettingsFile.Contents = ViewModelBuilder.SettingsJson(PickedFolder);
        string before = _builder.SettingsFile.Contents;
        GameFolderViewModel viewModel = _builder.Locating(ViewModelBuilder.Location(KnownFolder, DatFileSource.StandingStoneGames)).GameFolder();
        await viewModel.StartAsync();

        // Act
        viewModel.DeclineCommand.Execute(null);

        // Assert
        viewModel.PromptText.ShouldBe(GameFolderTexts.Lost(PickedFolder));
        _builder.SettingsFile.Contents.ShouldBe(before);
    }

    [Fact]
    public async Task ChooseFolderAsync_WithAFolderThatHoldsTheGame_SavesItWithoutAQuestion()
    {
        // Arrange
        _builder.Files.AddGame(PickedFolder);
        GameFolderViewModel viewModel = _builder.PickingFolder(PickedFolder).GameFolder();
        await viewModel.StartAsync();

        // Act: a folder the player picks counts like the CLI's -d (ADR-0069 §2).
        await viewModel.ChooseFolderAsync();

        // Assert
        viewModel.IsPanelVisible.ShouldBeFalse();
        _builder.Store.Current.GameFolder.ShouldBe(PickedFolder);
    }

    [Fact]
    public async Task ChooseFolderAsync_WithAFolderWithoutTheGame_RefusesIt()
    {
        // Arrange
        GameFolderViewModel viewModel = _builder.PickingFolder(PickedFolder).GameFolder();
        await viewModel.StartAsync();

        // Act
        await viewModel.ChooseFolderAsync();

        // Assert
        viewModel.IsPanelVisible.ShouldBeTrue();
        viewModel.PromptText.ShouldBe(SettingsTexts.NoGameIn(PickedFolder));
        _builder.Store.Current.GameFolder.ShouldBeNull();
        _builder.SettingsFile.Contents.ShouldBeNull();
    }

    [Fact]
    public async Task ChooseFolderAsync_WhenThePlayerCancels_KeepsTheQuestion()
    {
        // Arrange
        GameFolderViewModel viewModel = _builder
            .Locating(ViewModelBuilder.Location(ScannedFolder, DatFileSource.DiskScan))
            .PickingFolder(null)
            .GameFolder();
        await viewModel.StartAsync();

        // Act
        await viewModel.ChooseFolderAsync();

        // Assert
        viewModel.IsQuestionVisible.ShouldBeTrue();
        viewModel.PromptText.ShouldBe(GameFolderTexts.FoundOne(ScannedFolder, DatFileSource.DiskScan, needsConfirmation: true));
        _builder.SettingsFile.Contents.ShouldBeNull();
    }

    [Fact]
    public async Task ChooseFolderAsync_WhenThePickerThrows_SaysSoAndKeepsTheButton()
    {
        // Arrange
        _builder.Picker.PickGameFolderAsync().Returns(Task.FromException<string?>(new InvalidOperationException("no window")));
        GameFolderViewModel viewModel = _builder.GameFolder();
        await viewModel.StartAsync();

        // Act
        await viewModel.ChooseFolderAsync();

        // Assert
        viewModel.StatusText.ShouldBe(GameFolderTexts.ChooseFailed);
        viewModel.ChooseFolderCommand.CanExecute(null).ShouldBeTrue();
    }

    [Fact]
    public async Task ChooseFolderAsync_WhenSomethingFailsAfterThePick_SaysSoAndKeepsTheButton()
    {
        // Arrange: not an IO error, so the store does not catch it.
        _builder.Files.AddGame(PickedFolder);
        _builder.SettingsFile.WriteFailure = new InvalidOperationException("bug");
        GameFolderViewModel viewModel = _builder.PickingFolder(PickedFolder).GameFolder();
        await viewModel.StartAsync();

        // Act
        await viewModel.ChooseFolderAsync();

        // Assert
        viewModel.StatusText.ShouldBe(GameFolderTexts.ChooseFailed);
        viewModel.ChooseFolderCommand.CanExecute(null).ShouldBeTrue();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task StartAsync_WithAnUnusableFileAndOneKnownInstall_AsksBeforeItSavesAnything(bool unreadable)
    {
        // Arrange: a file that cannot be read may only be locked for now, so no save moves it aside unasked.
        const string unusable = "{";
        _builder.SettingsFile.Contents = unusable;
        if (unreadable)
        {
            _builder.SettingsFile.ReadFailure = new IOException("locked");
        }

        GameFolderViewModel viewModel = _builder.Locating(ViewModelBuilder.Location(KnownFolder, DatFileSource.StandingStoneGames)).GameFolder();

        // Act
        await viewModel.StartAsync();

        // Assert
        viewModel.IsQuestionVisible.ShouldBeTrue();
        viewModel.PromptText.ShouldBe(GameFolderTexts.FoundOne(KnownFolder, DatFileSource.StandingStoneGames, needsConfirmation: false));
        _builder.Store.Current.GameFolder.ShouldBeNull();
        _builder.SettingsFile.Contents.ShouldBe(unusable);
        _builder.SettingsFile.SetAsideContents.ShouldBeNull();
    }

    [Fact]
    public async Task Confirm_AfterAnUnusableFile_SetsTheOldFileAsideAndSavesTheFolder()
    {
        // Arrange
        _builder.SettingsFile.Contents = "{";
        GameFolderViewModel viewModel = _builder.Locating(ViewModelBuilder.Location(KnownFolder, DatFileSource.StandingStoneGames)).GameFolder();
        await viewModel.StartAsync();

        // Act
        viewModel.Confirm();

        // Assert
        _builder.Store.Current.GameFolder.ShouldBe(KnownFolder);
        _builder.SettingsFile.SetAsideContents.ShouldBe("{");
        viewModel.IsPanelVisible.ShouldBeFalse();
    }

    [Fact]
    public async Task Confirm_AfterAnUnusableFileWhenTheSaveFails_KeepsTheNoteAndSaysTheSaveFailed()
    {
        // Arrange: the old file cannot be moved, so nothing was written and nothing moved.
        _builder.SettingsFile.Contents = "{";
        _builder.SettingsFile.SetAsideFailure = new IOException("locked");
        GameFolderViewModel viewModel = _builder.Locating(ViewModelBuilder.Location(KnownFolder, DatFileSource.Steam)).GameFolder();
        await viewModel.StartAsync();

        // Act
        viewModel.Confirm();

        // Assert
        viewModel.StatusText.ShouldBe($"{SettingsTexts.FileBroken} {GameFolderTexts.SaveFailed}");
        _builder.SettingsFile.Contents.ShouldBe("{");
    }

    [Fact]
    public async Task StartAsync_WithADroppedValueAndOneKnownInstall_KeepsTheNoteAfterTheSave()
    {
        // Arrange: a save the player did not make must not hide what the load dropped.
        _builder.SettingsFile.Contents = ViewModelBuilder.SettingsJson(translationFile: Path.Combine("translations", "polish.txt"));
        GameFolderViewModel viewModel = _builder.Locating(ViewModelBuilder.Location(KnownFolder, DatFileSource.Registry)).GameFolder();

        // Act
        await viewModel.StartAsync();

        // Assert
        _builder.Store.Current.GameFolder.ShouldBe(KnownFolder);
        viewModel.StatusText.ShouldBe(SettingsTexts.TranslationFileDropped);
    }

    [Fact]
    public async Task SettingsSave_ThatFailsAfterALoadNote_KeepsTheNote()
    {
        // Arrange
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        builder.SettingsFile.Contents = ViewModelBuilder.SettingsJson(
            ViewModelBuilder.SavedGameFolder, Path.Combine("translations", "polish.txt"));
        GameFolderViewModel viewModel = builder.GameFolder();
        await viewModel.StartAsync();
        builder.SettingsFile.WriteFailure = new IOException("disk full");

        // Act: the settings window shows its own error; the main window must keep the note.
        builder.Store.Save(builder.Store.Current);

        // Assert
        viewModel.StatusText.ShouldBe(SettingsTexts.TranslationFileDropped);
    }

    [Fact]
    public async Task SettingsSave_ThatFailsAfterTheOldFileWasSetAside_SaysWhereTheOldFileIs()
    {
        // Arrange
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        builder.SettingsFile.Contents = "{";
        GameFolderViewModel viewModel = builder.GameFolder();
        await viewModel.StartAsync();
        builder.SettingsFile.WriteFailure = new IOException("disk full");

        // Act
        builder.Store.Save(DesktopSettings.Default with { GameFolder = ViewModelBuilder.SavedGameFolder });

        // Assert
        viewModel.StatusText.ShouldBe(SettingsTexts.FileSetAside);
        builder.SettingsFile.SetAsideContents.ShouldBe("{");
    }

    [Fact]
    public async Task SettingsSave_AfterALoadNote_TakesTheNoteAway()
    {
        // Arrange: the note speaks about the file the save has just replaced.
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        builder.SettingsFile.Contents = "{";
        GameFolderViewModel viewModel = builder.GameFolder();
        await viewModel.StartAsync();
        viewModel.StatusText.ShouldBe(SettingsTexts.FileBroken);

        // Act
        builder.Store.Save(DesktopSettings.Default with { GameFolder = ViewModelBuilder.SavedGameFolder });

        // Assert
        viewModel.IsStatusVisible.ShouldBeFalse();
    }

    [Fact]
    public async Task ChooseFolderAsync_WhileTheSearchRuns_DropsTheSearchResult()
    {
        // Arrange: the search would find one known install, which is saved with no question.
        using ManualResetEventSlim release = new();
        StallSearch(release, ViewModelBuilder.Location(KnownFolder, DatFileSource.StandingStoneGames));
        _builder.Files.AddGame(PickedFolder);
        GameFolderViewModel viewModel = _builder.PickingFolder(PickedFolder).GameFolder();
        Task start = viewModel.StartAsync();
        viewModel.PromptText.ShouldBe(GameFolderTexts.Searching);

        // Act
        await viewModel.ChooseFolderAsync();
        release.Set();
        await start;

        // Assert: the late result must not replace what the player picked.
        _builder.Store.Current.GameFolder.ShouldBe(PickedFolder);
        viewModel.IsPanelVisible.ShouldBeFalse();
    }

    [Fact]
    public async Task DropPendingScan_WhileTheSearchRuns_AsksForTheFolderAndIgnoresTheResult()
    {
        // Arrange: the player opens the settings window while the search runs.
        using ManualResetEventSlim release = new();
        StallSearch(release, ViewModelBuilder.Location(KnownFolder, DatFileSource.StandingStoneGames));
        GameFolderViewModel viewModel = _builder.GameFolder();
        Task start = viewModel.StartAsync();

        // Act
        viewModel.DropPendingScan();
        release.Set();
        await start;

        // Assert
        viewModel.PromptText.ShouldBe(GameFolderTexts.ChooseByHand);
        _builder.Store.Current.GameFolder.ShouldBeNull();
        _builder.SettingsFile.Contents.ShouldBeNull();
    }

    [Fact]
    public async Task ChooseFolderAsync_WhileTheDialogIsOpen_IgnoresASecondClick()
    {
        // Arrange
        TaskCompletionSource<string?> dialog = new();
        _builder.Picker.PickGameFolderAsync().Returns(dialog.Task);
        GameFolderViewModel viewModel = _builder.GameFolder();
        await viewModel.StartAsync();
        Task first = viewModel.ChooseFolderAsync();

        // Act
        bool canClickAgain = viewModel.ChooseFolderCommand.CanExecute(null);
        await viewModel.ChooseFolderAsync();
        dialog.SetResult(null);
        await first;

        // Assert: a second dialog over the first would confuse the player.
        canClickAgain.ShouldBeFalse();
        await _builder.Picker.Received(1).PickGameFolderAsync();
        viewModel.ChooseFolderCommand.CanExecute(null).ShouldBeTrue();
    }

    [Fact]
    public async Task ChooseCommand_OnAnEntryFromAListThatIsGone_SavesNothing()
    {
        // Arrange: the player picked a folder without the game, which replaced the list.
        GameFolderViewModel viewModel = _builder
            .Locating(
                ViewModelBuilder.Location(KnownFolder, DatFileSource.StandingStoneGames),
                ViewModelBuilder.Location(ScannedFolder, DatFileSource.DiskScan))
            .PickingFolder(PickedFolder)
            .GameFolder();
        await viewModel.StartAsync();
        GameFolderCandidateViewModel staleEntry = viewModel.Candidates[1];
        await viewModel.ChooseFolderAsync();

        // Act
        staleEntry.ChooseCommand.Execute(null);

        // Assert
        viewModel.IsCandidateListVisible.ShouldBeFalse();
        _builder.Store.Current.GameFolder.ShouldBeNull();
        _builder.SettingsFile.Contents.ShouldBeNull();
    }

    [Fact]
    public async Task StartAsync_WhenTheSettingsReadThrowsSomethingUnexpected_AsksForTheFolder()
    {
        // Arrange: not an IO error, so the store does not catch it; the first run must not stop.
        _builder.SettingsFile.Contents = ViewModelBuilder.SettingsJson(PickedFolder);
        _builder.SettingsFile.ReadFailure = new InvalidOperationException("bug");
        GameFolderViewModel viewModel = _builder.GameFolder();

        // Act
        await viewModel.StartAsync();

        // Assert
        viewModel.IsPanelVisible.ShouldBeTrue();
        viewModel.PromptText.ShouldBe(GameFolderTexts.NotFound);
        viewModel.ChooseFolderCommand.CanExecute(null).ShouldBeTrue();
    }

    [Fact]
    public async Task DropPendingScan_WhileTheSearchForALostFolderRuns_NamesTheLostFolder()
    {
        // Arrange
        using ManualResetEventSlim release = new();
        _builder.SettingsFile.Contents = ViewModelBuilder.SettingsJson(PickedFolder);
        StallSearch(release, ViewModelBuilder.Location(KnownFolder, DatFileSource.StandingStoneGames));
        GameFolderViewModel viewModel = _builder.GameFolder();
        Task start = viewModel.StartAsync();

        // Act
        viewModel.DropPendingScan();
        release.Set();
        await start;

        // Assert
        viewModel.PromptText.ShouldBe(GameFolderTexts.Lost(PickedFolder));
        _builder.Store.Current.GameFolder.ShouldBe(PickedFolder);
    }

    [Fact]
    public async Task DropPendingScan_WhileTheSearchRuns_LogsThatTheSearchIsDropped()
    {
        // Arrange: without this line a dropped search and one that found nothing look the same in the log (#1682).
        using ManualResetEventSlim release = new();
        using CapturingLoggerFactory loggerFactory = new();
        _builder.GameFolderLogger = new Logger<GameFolderViewModel>(loggerFactory);
        StallSearch(release, ViewModelBuilder.Location(KnownFolder, DatFileSource.StandingStoneGames));
        GameFolderViewModel viewModel = _builder.GameFolder();
        Task start = viewModel.StartAsync();

        // Act
        viewModel.DropPendingScan();
        release.Set();
        await start;

        // Assert
        CapturingLoggerFactory.LogEntry entry = loggerFactory.Entries.ShouldHaveSingleItem();
        entry.Level.ShouldBe(LogLevel.Information);
        entry.Message.ShouldContain("started choosing the game folder while the search ran");
    }

    [Fact]
    public void DropPendingScan_WithNoSearchRunning_LogsNothing()
    {
        // Arrange
        using CapturingLoggerFactory loggerFactory = new();
        _builder.GameFolderLogger = new Logger<GameFolderViewModel>(loggerFactory);
        GameFolderViewModel viewModel = _builder.GameFolder();

        // Act
        viewModel.DropPendingScan();

        // Assert
        loggerFactory.Entries.ShouldBeEmpty();
    }

    [Fact]
    public async Task StartAsync_AfterThePlayerStartedChoosingWithALostFolder_NamesTheLostFolder()
    {
        // Arrange
        _builder.SettingsFile.Contents = ViewModelBuilder.SettingsJson(PickedFolder);
        GameFolderViewModel viewModel = _builder.GameFolder();
        viewModel.DropPendingScan();

        // Act
        await viewModel.StartAsync();

        // Assert
        viewModel.PromptText.ShouldBe(GameFolderTexts.Lost(PickedFolder));
        _builder.Locator.DidNotReceive().LocateAll(Arg.Any<Action<string>?>());
    }

    [Fact]
    public async Task StartAsync_AfterThePlayerStartedChoosing_AsksForTheFolderWithoutSearching()
    {
        // Arrange: a search started now would be dropped anyway, and the panel would wait for it forever.
        GameFolderViewModel viewModel = _builder.Locating(ViewModelBuilder.Location(KnownFolder, DatFileSource.Steam)).GameFolder();
        viewModel.DropPendingScan();

        // Act
        await viewModel.StartAsync();

        // Assert
        viewModel.PromptText.ShouldBe(GameFolderTexts.ChooseByHand);
        _builder.Locator.DidNotReceive().LocateAll(Arg.Any<Action<string>?>());
    }

    [Fact]
    public async Task StartAsync_CalledTwice_SearchesOnce()
    {
        // Arrange: the window starts the first run on its own; a test or a second open may call it too.
        GameFolderViewModel viewModel = _builder.GameFolder();

        // Act
        await viewModel.StartAsync();
        await viewModel.StartAsync();

        // Assert
        _builder.Locator.Received(1).LocateAll(Arg.Any<Action<string>?>());
    }

    [Fact]
    public async Task StartAsync_WithValuesTheLoadDropped_ShowsWhyInTheStatusLine()
    {
        // Arrange
        ViewModelBuilder builder = ViewModelBuilder.WithASavedGame();
        builder.SettingsFile.Contents = ViewModelBuilder.SettingsJson(
            ViewModelBuilder.SavedGameFolder, Path.Combine("translations", "polish.txt"));
        GameFolderViewModel viewModel = builder.GameFolder();

        // Act
        await viewModel.StartAsync();

        // Assert
        viewModel.IsStatusVisible.ShouldBeTrue();
        viewModel.StatusText.ShouldBe(SettingsTexts.TranslationFileDropped);
    }

    [Fact]
    public async Task StartAsync_WhenTheFoundFolderCannotBeSaved_UsesItAndSaysSo()
    {
        // Arrange
        _builder.SettingsFile.WriteFailure = new IOException("disk full");
        GameFolderViewModel viewModel = _builder.Locating(ViewModelBuilder.Location(KnownFolder, DatFileSource.Steam)).GameFolder();

        // Act
        await viewModel.StartAsync();

        // Assert
        viewModel.IsPanelVisible.ShouldBeFalse();
        viewModel.StatusText.ShouldBe(GameFolderTexts.SaveFailed);
        _builder.Store.Current.GameFolder.ShouldBe(KnownFolder);
    }

    [Fact]
    public async Task SettingsSave_WithAFolderThatHoldsTheGame_EndsTheFirstRun()
    {
        // Arrange
        GameFolderViewModel viewModel = _builder.GameFolder();
        await viewModel.StartAsync();
        _builder.Files.AddGame(PickedFolder);

        // Act: the settings window saves through the same store.
        _builder.Store.Save(_builder.Store.Current with { GameFolder = PickedFolder });

        // Assert
        viewModel.IsPanelVisible.ShouldBeFalse();
    }

    [Fact]
    public async Task StartAsync_WithOneKnownInstallWhileTheGateIsBusy_AsksInsteadOfSavingOnItsOwn()
    {
        // Arrange: another operation holds the busy gate, so the save waits for the player's "Tak" (#42).
        GameFolderViewModel viewModel = _builder.Locating(ViewModelBuilder.Location(KnownFolder, DatFileSource.Steam)).GameFolder();
        _builder.Gate.TryEnter();

        // Act
        await viewModel.StartAsync();

        // Assert
        viewModel.IsQuestionVisible.ShouldBeTrue();
        viewModel.PromptText.ShouldNotBeNull().ShouldStartWith($"Znaleziono grę w folderze {KnownFolder}");
        _builder.Store.Current.GameFolder.ShouldBeNull();
    }

    [Fact]
    public async Task Confirm_WhileAnotherOperationHoldsTheGate_KeepsThePanelSavesNothingAndSaysWhy()
    {
        // Arrange
        GameFolderViewModel viewModel = _builder.Locating(ViewModelBuilder.Location(ScannedFolder, DatFileSource.DiskScan)).GameFolder();
        await viewModel.StartAsync();
        _builder.Gate.TryEnter();

        // Act
        viewModel.Confirm();

        // Assert
        viewModel.IsPanelVisible.ShouldBeTrue();
        viewModel.StatusText.ShouldBe("Trwa inna operacja. Wybierz folder, gdy się skończy.");
        _builder.Store.Current.GameFolder.ShouldBeNull();
    }

    [Fact]
    public async Task Confirm_WhenTheGateIsFree_TakesItOnlyForTheSave()
    {
        // Arrange
        GameFolderViewModel viewModel = _builder.Locating(ViewModelBuilder.Location(ScannedFolder, DatFileSource.DiskScan)).GameFolder();
        await viewModel.StartAsync();
        List<bool> gateStates = [];
        _builder.Store.Saved += (_, _) => gateStates.Add(_builder.Gate.IsBusy);

        // Act
        viewModel.Confirm();

        // Assert
        gateStates.ShouldBe([true]);
        _builder.Gate.IsBusy.ShouldBeFalse();
        _builder.Store.Current.GameFolder.ShouldBe(ScannedFolder);
    }

    [Fact]
    public void Start_TheStartFaultsInItsOwnCatch_WritesTheLastExceptionToTheLog()
    {
        // Arrange: the window does not await its start, so only Forget can log the fault (#1672).
        using CapturingLoggerFactory loggerFactory = new();
        _builder.GameFolderLogger = new Logger<GameFolderViewModel>(loggerFactory);
        GameFolderViewModel viewModel = _builder.GameFolder();
        List<InvalidOperationException> thrown = [];
        viewModel.PropertyChanged += (_, _) =>
        {
            InvalidOperationException bug = new("a bug in a binding");
            thrown.Add(bug);
            throw bug;
        };

        // Act
        viewModel.Start();

        // Assert: the start's catch shows the folder button, which throws again and ends the task.
        loggerFactory.Entries.Where(entry => entry.Exception == thrown[^1]).ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Error);
    }

    [Fact]
    public void ChooseFolderCommand_TheChoiceFaultsBeforeItsTry_WritesTheExceptionToTheLog()
    {
        // Arrange
        using CapturingLoggerFactory loggerFactory = new();
        _builder.GameFolderLogger = new Logger<GameFolderViewModel>(loggerFactory);
        GameFolderViewModel viewModel = _builder.GameFolder();
        InvalidOperationException bug = new("a bug in a binding");
        viewModel.ChooseFolderCommand.CanExecuteChanged += (_, _) => throw bug;

        // Act
        viewModel.ChooseFolderCommand.Execute(null);

        // Assert
        loggerFactory.Entries.Where(entry => entry.Exception == bug).ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Error);
    }

    private void StallSearch(ManualResetEventSlim release, params DatFileLocation[] locations)
    {
        foreach (DatFileLocation location in locations)
        {
            _builder.Files.Add(location.Path);
        }

        _builder.Locator.LocateAll(Arg.Any<Action<string>?>()).Returns(_ =>
        {
            release.Wait(TimeSpan.FromSeconds(10));
            return Result.Success<IReadOnlyList<DatFileLocation>>(locations);
        });
    }
}

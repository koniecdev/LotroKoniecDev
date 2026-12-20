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

    [Fact]
    public async Task SearchAgainAsync_AfterNothingWasFound_FindsTheGameInstalledSinceThen()
    {
        // Arrange
        GameFolderViewModel viewModel = _builder.GameFolder();
        await viewModel.StartAsync();
        viewModel.PromptText.ShouldBe(GameFolderTexts.NotFound);
        _builder.Locating(ViewModelBuilder.Location(KnownFolder, DatFileSource.StandingStoneGames));

        // Act
        await viewModel.SearchAgainAsync();

        // Assert: the same rules as at start, so one known install is saved with no question (ADR-0069 §2).
        viewModel.IsPanelVisible.ShouldBeFalse();
        _builder.Store.Current.GameFolder.ShouldBe(KnownFolder);
    }

    [Fact]
    public async Task SearchAgainAsync_AfterThePickerWasClosedWithNoChoice_ScansAgainAndOffersTheNewResult()
    {
        // Arrange: the start's scan ends while the picker is open, so its result is dropped.
        using ManualResetEventSlim release = new();
        StallFirstSearch(release, [], [ViewModelBuilder.Location(ScannedFolder, DatFileSource.DiskScan)]);
        TaskCompletionSource<string?> dialog = new();
        _builder.Picker.PickGameFolderAsync().Returns(dialog.Task);
        GameFolderViewModel viewModel = _builder.GameFolder();
        Task start = viewModel.StartAsync();
        Task choose = viewModel.ChooseFolderAsync();
        release.Set();
        await start;
        dialog.SetResult(null);
        await choose;

        // Act
        await viewModel.SearchAgainAsync();

        // Assert
        viewModel.IsQuestionVisible.ShouldBeTrue();
        viewModel.PromptText.ShouldBe(GameFolderTexts.FoundOne(ScannedFolder, DatFileSource.DiskScan, needsConfirmation: true));
    }

    [Fact]
    public async Task SearchAgainAsync_WhileADroppedScanStillRuns_UsesItsResultWithoutASecondScan()
    {
        // Arrange: the settings window dropped the start's scan, which cannot be cancelled and still reads the disks.
        using ManualResetEventSlim release = new();
        StallSearch(release, ViewModelBuilder.Location(KnownFolder, DatFileSource.StandingStoneGames));
        GameFolderViewModel viewModel = _builder.GameFolder();
        List<string?> saved = [];
        _builder.Store.Saved += (_, _) => saved.Add(_builder.Store.Current.GameFolder);
        Task start = viewModel.StartAsync();
        viewModel.DropPendingScan();

        // Act
        Task again = viewModel.SearchAgainAsync();
        release.Set();
        await again;
        await start;

        // Assert: one scan, and its result offered once, so the one known install is saved once.
        _builder.Locator.Received(1).LocateAll(Arg.Any<Action<string>?>());
        saved.ShouldBe([KnownFolder]);
        viewModel.IsPanelVisible.ShouldBeFalse();
    }

    [Fact]
    public async Task SearchAgainAsync_WhileADroppedScanStillRuns_LogsThatItWaitsForThatScan()
    {
        // Arrange: a joined scan writes no locator lines of its own, so the log must say why (#1682).
        using ManualResetEventSlim release = new();
        using CapturingLoggerFactory loggerFactory = new();
        _builder.GameFolderLogger = new Logger<GameFolderViewModel>(loggerFactory);
        StallSearch(release);
        GameFolderViewModel viewModel = _builder.GameFolder();
        Task start = viewModel.StartAsync();
        viewModel.DropPendingScan();

        // Act
        Task again = viewModel.SearchAgainAsync();
        release.Set();
        await again;
        await start;

        // Assert
        loggerFactory.Entries.Select(entry => (entry.Level, entry.Message)).ShouldBe(
        [
            (LogLevel.Information, "The player started choosing the game folder while the search ran; the search's result will not be used"),
            (LogLevel.Information, "The player started the search for the game again"),
            (LogLevel.Information, "The new search waits for the scan that still runs and uses its result")
        ]);
    }

    [Fact]
    public async Task SearchAgainAsync_AfterTheJoinedScanIsDroppedAgain_SavesNothing()
    {
        // Arrange
        using ManualResetEventSlim release = new();
        StallSearch(release, ViewModelBuilder.Location(KnownFolder, DatFileSource.StandingStoneGames));
        GameFolderViewModel viewModel = _builder.GameFolder();
        Task start = viewModel.StartAsync();
        viewModel.DropPendingScan();
        Task again = viewModel.SearchAgainAsync();

        // Act
        viewModel.DropPendingScan();
        release.Set();
        await again;
        await start;

        // Assert
        viewModel.PromptText.ShouldBe(GameFolderTexts.ChooseByHand);
        _builder.Store.Current.GameFolder.ShouldBeNull();
        _builder.SettingsFile.Contents.ShouldBeNull();
    }

    [Fact]
    public async Task DropPendingScan_WhileTheNewSearchRuns_AsksForTheFolderAndIgnoresTheResult()
    {
        // Arrange
        GameFolderViewModel viewModel = _builder.GameFolder();
        await viewModel.StartAsync();
        using ManualResetEventSlim release = new();
        StallSearch(release, ViewModelBuilder.Location(KnownFolder, DatFileSource.StandingStoneGames));
        Task again = viewModel.SearchAgainAsync();

        // Act: the player opens the settings window while the new search runs.
        viewModel.DropPendingScan();
        release.Set();
        await again;

        // Assert
        viewModel.PromptText.ShouldBe(GameFolderTexts.ChooseByHand);
        _builder.Store.Current.GameFolder.ShouldBeNull();
        _builder.SettingsFile.Contents.ShouldBeNull();
    }

    [Fact]
    public async Task ChooseFolderAsync_WhileTheNewSearchRuns_DropsItsResult()
    {
        // Arrange
        _builder.Files.AddGame(PickedFolder);
        GameFolderViewModel viewModel = _builder.PickingFolder(PickedFolder).GameFolder();
        await viewModel.StartAsync();
        using ManualResetEventSlim release = new();
        StallSearch(release, ViewModelBuilder.Location(KnownFolder, DatFileSource.StandingStoneGames));
        Task again = viewModel.SearchAgainAsync();

        // Act
        await viewModel.ChooseFolderAsync();
        release.Set();
        await again;

        // Assert: the late result must not replace what the player picked.
        _builder.Store.Current.GameFolder.ShouldBe(PickedFolder);
        viewModel.IsPanelVisible.ShouldBeFalse();
    }

    [Fact]
    public async Task SearchAgainAsync_WithALostFolderAndNoInstall_NamesTheLostFolder()
    {
        // Arrange
        _builder.SettingsFile.Contents = ViewModelBuilder.SettingsJson(PickedFolder);
        GameFolderViewModel viewModel = _builder.GameFolder();
        viewModel.DropPendingScan();
        await viewModel.StartAsync();
        viewModel.PromptText.ShouldBe(GameFolderTexts.Lost(PickedFolder));

        // Act
        await viewModel.SearchAgainAsync();

        // Assert
        viewModel.PromptText.ShouldBe(GameFolderTexts.LostAndNotFound(PickedFolder));
        _builder.Store.Current.GameFolder.ShouldBe(PickedFolder);
    }

    [Fact]
    public async Task SearchAgainAsync_WhenTheLostFolderHoldsTheGameAgain_UsesItWithoutAQuestionOrASearch()
    {
        // Arrange: the drive with the saved folder is back; a search could even find that same folder.
        _builder.SettingsFile.Contents = ViewModelBuilder.SettingsJson(PickedFolder);
        GameFolderViewModel viewModel = _builder.GameFolder();
        viewModel.DropPendingScan();
        await viewModel.StartAsync();
        _builder.Files.AddGame(PickedFolder);

        // Act
        await viewModel.SearchAgainAsync();

        // Assert: a saved folder that holds the game is used with no question (ADR-0069, amendment of 2026-11-17, point 3).
        viewModel.IsPanelVisible.ShouldBeFalse();
        _builder.Store.Current.GameFolder.ShouldBe(PickedFolder);
        _builder.Locator.DidNotReceive().LocateAll(Arg.Any<Action<string>?>());
    }

    [Fact]
    public async Task SearchAgainAsync_AfterAStatusLine_RemovesIt()
    {
        // Arrange: a refused save left a line under the panel.
        GameFolderViewModel viewModel = _builder.Locating(ViewModelBuilder.Location(ScannedFolder, DatFileSource.DiskScan)).GameFolder();
        await viewModel.StartAsync();
        _builder.Gate.TryEnter();
        viewModel.Confirm();
        _builder.Gate.Exit();
        viewModel.StatusText.ShouldBe(GameFolderTexts.Busy);

        // Act
        await viewModel.SearchAgainAsync();

        // Assert
        viewModel.IsStatusVisible.ShouldBeFalse();
    }

    [Fact]
    public async Task SearchAgainAsync_WhileTheSearchRuns_ReturnsAtOnce()
    {
        // Arrange
        using ManualResetEventSlim release = new();
        StallSearch(release);
        GameFolderViewModel viewModel = _builder.GameFolder();
        Task start = viewModel.StartAsync();

        // Act
        Task again = viewModel.SearchAgainAsync();
        bool returnedAtOnce = again.IsCompleted;
        release.Set();
        await start;

        // Assert
        returnedAtOnce.ShouldBeTrue();
        viewModel.PromptText.ShouldBe(GameFolderTexts.NotFound);
    }

    [Fact]
    public async Task SearchAgainAsync_WhileThePickerIsOpen_LetsNoResultChooseForThePlayer()
    {
        // Arrange
        TaskCompletionSource<string?> dialog = new();
        _builder.Picker.PickGameFolderAsync().Returns(dialog.Task);
        GameFolderViewModel viewModel = _builder.GameFolder();
        await viewModel.StartAsync();
        _builder.Locating(ViewModelBuilder.Location(KnownFolder, DatFileSource.StandingStoneGames));
        Task choose = viewModel.ChooseFolderAsync();

        // Act
        await viewModel.SearchAgainAsync();
        dialog.SetResult(null);
        await choose;

        // Assert
        _builder.Store.Current.GameFolder.ShouldBeNull();
        viewModel.PromptText.ShouldBe(GameFolderTexts.NotFound);
    }

    [Fact]
    public async Task SearchAgainCommand_DuringTheSearch_IsOffAndComesBackWhenItEnds()
    {
        // Arrange: a button asks the command again only when it raises the change.
        using ManualResetEventSlim release = new();
        StallSearch(release);
        GameFolderViewModel viewModel = _builder.GameFolder();
        List<bool> shown = [];
        viewModel.SearchAgainCommand.CanExecuteChanged += (_, _) => shown.Add(viewModel.SearchAgainCommand.CanExecute(null));

        // Act
        Task start = viewModel.StartAsync();
        bool duringTheSearch = viewModel.SearchAgainCommand.CanExecute(null);
        release.Set();
        await start;

        // Assert
        duringTheSearch.ShouldBeFalse();
        shown.ShouldBe([false, true]);
    }

    [Fact]
    public async Task SearchAgainCommand_WhileThePickerIsOpen_IsOffAndComesBackWhenItCloses()
    {
        // Arrange
        TaskCompletionSource<string?> dialog = new();
        _builder.Picker.PickGameFolderAsync().Returns(dialog.Task);
        GameFolderViewModel viewModel = _builder.GameFolder();
        await viewModel.StartAsync();
        List<bool> shown = [];
        viewModel.SearchAgainCommand.CanExecuteChanged += (_, _) => shown.Add(viewModel.SearchAgainCommand.CanExecute(null));

        // Act
        Task choose = viewModel.ChooseFolderAsync();
        bool whilePicking = viewModel.SearchAgainCommand.CanExecute(null);
        dialog.SetResult(null);
        await choose;

        // Assert
        whilePicking.ShouldBeFalse();
        shown.ShouldBe([false, true]);
    }

    [Fact]
    public async Task DropPendingScan_WhileTheSearchRuns_TurnsTheSearchAgainCommandBackOn()
    {
        // Arrange: the settings window drops the search without the picker, so nothing else tells the button.
        using ManualResetEventSlim release = new();
        StallSearch(release);
        GameFolderViewModel viewModel = _builder.GameFolder();
        Task start = viewModel.StartAsync();
        List<bool> shown = [];
        viewModel.SearchAgainCommand.CanExecuteChanged += (_, _) => shown.Add(viewModel.SearchAgainCommand.CanExecute(null));

        // Act
        viewModel.DropPendingScan();
        release.Set();
        await start;

        // Assert
        shown.ShouldBe([true]);
    }

    [Fact]
    public async Task SearchAgainCommand_WhenTheSearchFaultsBeforeItsScan_AsksForTheFolderAndStaysOn()
    {
        // Arrange: a bug in a binding throws once, when the search turns the button off.
        GameFolderViewModel viewModel = _builder.GameFolder();
        viewModel.DropPendingScan();
        await viewModel.StartAsync();
        viewModel.PromptText.ShouldBe(GameFolderTexts.ChooseByHand);
        bool hasThrown = false;
        viewModel.SearchAgainCommand.CanExecuteChanged += (_, _) =>
        {
            if (!hasThrown)
            {
                hasThrown = true;
                throw new InvalidOperationException("a bug in a binding");
            }
        };

        // Act
        viewModel.SearchAgainCommand.Execute(null);

        // Assert
        viewModel.PromptText.ShouldBe(GameFolderTexts.NotFound);
        viewModel.SearchAgainCommand.CanExecute(null).ShouldBeTrue();
    }

    [Fact]
    public async Task SearchAgainCommand_TheSearchFaultsInItsOwnCatch_WritesTheLastExceptionToTheLog()
    {
        // Arrange: the button does not await the search it starts, so only Forget can log its fault (#1672).
        using CapturingLoggerFactory loggerFactory = new();
        _builder.GameFolderLogger = new Logger<GameFolderViewModel>(loggerFactory);
        GameFolderViewModel viewModel = _builder.GameFolder();
        await viewModel.StartAsync();
        List<InvalidOperationException> thrown = [];
        viewModel.PropertyChanged += (_, _) =>
        {
            InvalidOperationException bug = new("a bug in a binding");
            thrown.Add(bug);
            throw bug;
        };

        // Act
        viewModel.SearchAgainCommand.Execute(null);

        // Assert: the search's catch shows the folder button, which throws again and ends the task.
        loggerFactory.Entries.Where(entry => entry.Exception == thrown[^1]).ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Error);
    }

    [Fact]
    public async Task SearchAgainAsync_WhileADroppedScanStillRuns_ShowsTheSearchText()
    {
        // Arrange
        using ManualResetEventSlim release = new();
        StallSearch(release);
        GameFolderViewModel viewModel = _builder.GameFolder();
        Task start = viewModel.StartAsync();
        viewModel.DropPendingScan();
        viewModel.PromptText.ShouldBe(GameFolderTexts.ChooseByHand);

        // Act
        Task again = viewModel.SearchAgainAsync();
        string? duringTheSearch = viewModel.PromptText;
        release.Set();
        await again;
        await start;

        // Assert
        duringTheSearch.ShouldBe(GameFolderTexts.Searching);
    }

    [Fact]
    public async Task SearchAgainAsync_WhenTheLostFolderHoldsTheGameAgain_RemovesTheStatusLine()
    {
        // Arrange: a refused save left a line under the panel of a lost folder.
        _builder.SettingsFile.Contents = ViewModelBuilder.SettingsJson(PickedFolder);
        GameFolderViewModel viewModel = _builder.Locating(ViewModelBuilder.Location(ScannedFolder, DatFileSource.DiskScan)).GameFolder();
        await viewModel.StartAsync();
        _builder.Gate.TryEnter();
        viewModel.Confirm();
        _builder.Gate.Exit();
        viewModel.StatusText.ShouldBe(GameFolderTexts.Busy);
        _builder.Files.AddGame(PickedFolder);

        // Act
        await viewModel.SearchAgainAsync();

        // Assert
        viewModel.IsPanelVisible.ShouldBeFalse();
        viewModel.IsStatusVisible.ShouldBeFalse();
    }

    [Fact]
    public async Task SearchAgainAsync_WhileAQuestionIsShown_TakesTheQuestionAwayAndATakClickSavesNothing()
    {
        // Arrange: the start asks about a scanned folder; the new search then stalls.
        using ManualResetEventSlim release = new();
        DatFileLocation scanned = ViewModelBuilder.Location(ScannedFolder, DatFileSource.DiskScan);
        _builder.Files.Add(scanned.Path);
        _builder.Locator.LocateAll(Arg.Any<Action<string>?>()).Returns(
            _ => Result.Success<IReadOnlyList<DatFileLocation>>([scanned]),
            _ =>
            {
                release.Wait(TimeSpan.FromSeconds(10));
                return Result.Success<IReadOnlyList<DatFileLocation>>([]);
            });
        GameFolderViewModel viewModel = _builder.GameFolder();
        await viewModel.StartAsync();
        viewModel.IsQuestionVisible.ShouldBeTrue();

        // Act
        Task again = viewModel.SearchAgainAsync();
        bool questionDuringTheSearch = viewModel.IsQuestionVisible;
        bool canConfirmDuringTheSearch = viewModel.ConfirmCommand.CanExecute(null);
        viewModel.Confirm();
        string? savedDuringTheSearch = _builder.Store.Current.GameFolder;
        release.Set();
        await again;

        // Assert
        questionDuringTheSearch.ShouldBeFalse();
        canConfirmDuringTheSearch.ShouldBeFalse();
        savedDuringTheSearch.ShouldBeNull();
        viewModel.PromptText.ShouldBe(GameFolderTexts.NotFound);
        _builder.Store.Current.GameFolder.ShouldBeNull();
    }

    [Fact]
    public async Task SearchAgainAsync_WhileAListIsShown_TakesTheListAwayAndAnOldEntrySavesNothing()
    {
        // Arrange
        using ManualResetEventSlim release = new();
        DatFileLocation known = ViewModelBuilder.Location(KnownFolder, DatFileSource.StandingStoneGames);
        DatFileLocation scanned = ViewModelBuilder.Location(ScannedFolder, DatFileSource.DiskScan);
        _builder.Files.Add(known.Path);
        _builder.Files.Add(scanned.Path);
        _builder.Locator.LocateAll(Arg.Any<Action<string>?>()).Returns(
            _ => Result.Success<IReadOnlyList<DatFileLocation>>([known, scanned]),
            _ =>
            {
                release.Wait(TimeSpan.FromSeconds(10));
                return Result.Success<IReadOnlyList<DatFileLocation>>([]);
            });
        GameFolderViewModel viewModel = _builder.GameFolder();
        await viewModel.StartAsync();
        GameFolderCandidateViewModel oldEntry = viewModel.Candidates[1];

        // Act
        Task again = viewModel.SearchAgainAsync();
        bool listDuringTheSearch = viewModel.IsCandidateListVisible;
        oldEntry.ChooseCommand.Execute(null);
        string? savedDuringTheSearch = _builder.Store.Current.GameFolder;
        release.Set();
        await again;

        // Assert
        listDuringTheSearch.ShouldBeFalse();
        savedDuringTheSearch.ShouldBeNull();
        _builder.Store.Current.GameFolder.ShouldBeNull();
    }

    [Fact]
    public async Task StartAsync_WhenTheSearchFaultsBeforeItsScan_AsksForTheFolderAndLeavesSearchAgainOn()
    {
        // Arrange: a bug in a binding throws once, when the start's search turns the button off.
        GameFolderViewModel viewModel = _builder.GameFolder();
        bool hasThrown = false;
        viewModel.SearchAgainCommand.CanExecuteChanged += (_, _) =>
        {
            if (!hasThrown)
            {
                hasThrown = true;
                throw new InvalidOperationException("a bug in a binding");
            }
        };

        // Act
        await viewModel.StartAsync();

        // Assert: no scan runs, so the button must not stay off.
        viewModel.PromptText.ShouldBe(GameFolderTexts.NotFound);
        viewModel.SearchAgainCommand.CanExecute(null).ShouldBeTrue();
    }

    [Fact]
    public async Task StartAsync_WhenTheSearchFaultsAfterItsScan_AsksForTheFolder()
    {
        // Arrange: a bug in a binding throws once, when the end of the scan turns the button back on.
        GameFolderViewModel viewModel = _builder.GameFolder();
        int raised = 0;
        viewModel.SearchAgainCommand.CanExecuteChanged += (_, _) =>
        {
            raised++;
            if (raised == 2)
            {
                throw new InvalidOperationException("a bug in a binding");
            }
        };

        // Act
        await viewModel.StartAsync();

        // Assert: the panel must not keep the search text when nothing is left to end it.
        viewModel.PromptText.ShouldBe(GameFolderTexts.NotFound);
    }

    [Fact]
    public async Task SearchAgainCommand_WhenTheSearchFaultsBeforeItsScan_WritesTheExceptionToTheLog()
    {
        // Arrange: a bug in a binding throws once, when the search turns the button off.
        using CapturingLoggerFactory loggerFactory = new();
        _builder.GameFolderLogger = new Logger<GameFolderViewModel>(loggerFactory);
        GameFolderViewModel viewModel = _builder.GameFolder();
        viewModel.DropPendingScan();
        await viewModel.StartAsync();
        InvalidOperationException bug = new("a bug in a binding");
        bool hasThrown = false;
        viewModel.SearchAgainCommand.CanExecuteChanged += (_, _) =>
        {
            if (!hasThrown)
            {
                hasThrown = true;
                throw bug;
            }
        };

        // Act
        viewModel.SearchAgainCommand.Execute(null);

        // Assert
        loggerFactory.Entries.Where(entry => entry.Exception == bug).ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Error);
    }

    [Fact]
    public async Task StartAsync_WhenTheSearchFaultsAfterItsScan_WritesTheExceptionToTheLog()
    {
        // Arrange: a bug in a binding throws once, when the end of the scan turns the button back on.
        using CapturingLoggerFactory loggerFactory = new();
        _builder.GameFolderLogger = new Logger<GameFolderViewModel>(loggerFactory);
        GameFolderViewModel viewModel = _builder.GameFolder();
        InvalidOperationException bug = new("a bug in a binding");
        int raised = 0;
        viewModel.SearchAgainCommand.CanExecuteChanged += (_, _) =>
        {
            raised++;
            if (raised == 2)
            {
                throw bug;
            }
        };

        // Act
        await viewModel.StartAsync();

        // Assert
        loggerFactory.Entries.Where(entry => entry.Exception == bug).ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Error);
    }

    [Fact]
    public async Task StartAsync_WhenTheSearchFaultsBeforeItsScan_WritesTheExceptionToTheLog()
    {
        // Arrange: a bug in a binding throws once, when the start's search turns the button off.
        using CapturingLoggerFactory loggerFactory = new();
        _builder.GameFolderLogger = new Logger<GameFolderViewModel>(loggerFactory);
        GameFolderViewModel viewModel = _builder.GameFolder();
        InvalidOperationException bug = new("a bug in a binding");
        bool hasThrown = false;
        viewModel.SearchAgainCommand.CanExecuteChanged += (_, _) =>
        {
            if (!hasThrown)
            {
                hasThrown = true;
                throw bug;
            }
        };

        // Act
        await viewModel.StartAsync();

        // Assert
        loggerFactory.Entries.Where(entry => entry.Exception == bug).ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Error);
    }

    [Fact]
    public async Task SearchAgainAsync_AfterAScanThatFaulted_ScansAgain()
    {
        // Arrange: the end of the start's scan throws twice (its offer, then its catch), so the scan's task faults.
        GameFolderViewModel viewModel = _builder.GameFolder();
        int raised = 0;
        bool throwsOnTheNextPanelChange = false;
        viewModel.SearchAgainCommand.CanExecuteChanged += (_, _) =>
        {
            raised++;
            if (raised == 2)
            {
                throwsOnTheNextPanelChange = true;
                throw new InvalidOperationException("a bug in a binding");
            }
        };
        viewModel.PropertyChanged += (_, _) =>
        {
            if (throwsOnTheNextPanelChange)
            {
                throwsOnTheNextPanelChange = false;
                throw new InvalidOperationException("a second bug in a binding");
            }
        };
        await viewModel.StartAsync();
        viewModel.PromptText.ShouldBe(GameFolderTexts.NotFound);
        _builder.Locating(ViewModelBuilder.Location(KnownFolder, DatFileSource.StandingStoneGames));

        // Act
        await viewModel.SearchAgainAsync();

        // Assert
        viewModel.IsPanelVisible.ShouldBeFalse();
        _builder.Store.Current.GameFolder.ShouldBe(KnownFolder);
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

    /// <summary>Only the first search waits for <paramref name="release"/>; every later one finds <paramref name="later"/>.</summary>
    private void StallFirstSearch(ManualResetEventSlim release, DatFileLocation[] first, DatFileLocation[] later)
    {
        foreach (DatFileLocation location in first.Concat(later))
        {
            _builder.Files.Add(location.Path);
        }

        _builder.Locator.LocateAll(Arg.Any<Action<string>?>()).Returns(
            _ =>
            {
                release.Wait(TimeSpan.FromSeconds(10));
                return Result.Success<IReadOnlyList<DatFileLocation>>(first);
            },
            _ => Result.Success<IReadOnlyList<DatFileLocation>>(later));
    }
}

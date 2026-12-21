using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.DesktopApp.Presentation.Settings;
using LotroKoniecDev.DesktopApp.Presentation.ViewModels;
using LotroKoniecDev.DesktopApp.Tests.Unit.Shared;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Primitives.Constants;
using LotroKoniecDev.Tests.Shared;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.DesktopApp.Tests.Unit.Tests;

public sealed class SettingsViewModelTests
{
    private static readonly string GameFolder = ViewModelBuilder.Rooted("Games", "LOTRO");
    private static readonly string TranslationFile = ViewModelBuilder.Rooted("Spolszczenie", "polish.txt");

    private readonly ViewModelBuilder _builder = new();

    [Fact]
    public void BeginEdit_WithSettingsInUse_FillsEveryField()
    {
        // Arrange
        _builder.Files.AddGame(GameFolder);
        _builder.Store.Save(new DesktopSettings(GameFolder, TranslationFile));
        SettingsViewModel viewModel = _builder.Settings();

        // Act
        viewModel.BeginEdit();

        // Assert
        viewModel.GameFolder.ShouldBe(GameFolder);
        viewModel.TranslationFile.ShouldBe(TranslationFile);
        viewModel.IsErrorVisible.ShouldBeFalse();
    }

    [Fact]
    public void BeginEdit_OnAFirstRun_ShowsTheDefaults()
    {
        // Arrange
        SettingsViewModel viewModel = _builder.Settings();

        // Act
        viewModel.BeginEdit();

        // Assert
        viewModel.GameFolder.ShouldBeEmpty();
        viewModel.TranslationFile.ShouldBeEmpty();
    }

    [Fact]
    public void Save_WithValidValues_SavesThemAndAsksToClose()
    {
        // Arrange
        _builder.Files.AddGame(GameFolder);
        _builder.Files.Add(TranslationFile);
        SettingsViewModel viewModel = Editing(GameFolder, TranslationFile);
        int closeRequests = 0;
        viewModel.CloseRequested += (_, _) => closeRequests++;

        // Act
        viewModel.SaveCommand.Execute(null);

        // Assert
        _builder.Store.Current.ShouldBe(new DesktopSettings(GameFolder, TranslationFile));
        _builder.SettingsFile.Contents.ShouldNotBeNull();
        closeRequests.ShouldBe(1);
    }

    [Fact]
    public void Save_WithSpacesAroundTheValues_SavesThemTrimmed()
    {
        // Arrange
        _builder.Files.AddGame(GameFolder);
        SettingsViewModel viewModel = Editing($"  {GameFolder}  ", "   ");

        // Act
        bool saved = viewModel.Save();

        // Assert
        saved.ShouldBeTrue();
        _builder.Store.Current.ShouldBe(new DesktopSettings(GameFolder, null));
    }

    [Theory]
    [InlineData("\"{0}\"")]
    [InlineData("  \"{0}\"  ")]
    [InlineData("\" {0} \"")]
    public void Save_WithPathsInQuotes_SavesThemWithoutTheQuotes(string format)
    {
        // Arrange: Explorer's "Copy as path" puts quotes around the path.
        _builder.Files.AddGame(GameFolder);
        _builder.Files.Add(TranslationFile);
        SettingsViewModel viewModel = Editing(
            string.Format(System.Globalization.CultureInfo.InvariantCulture, format, GameFolder),
            string.Format(System.Globalization.CultureInfo.InvariantCulture, format, TranslationFile));

        // Act
        bool saved = viewModel.Save();

        // Assert
        saved.ShouldBeTrue();
        _builder.Store.Current.GameFolder.ShouldBe(GameFolder);
        _builder.Store.Current.TranslationFileOverride.ShouldBe(TranslationFile);
    }

    [Fact]
    public void Save_WithOnlyTwoQuotesForTheTranslationFile_SavesNoOverride()
    {
        // Arrange
        _builder.Files.AddGame(GameFolder);
        SettingsViewModel viewModel = Editing(GameFolder, "\"\"");

        // Act
        bool saved = viewModel.Save();

        // Assert
        saved.ShouldBeTrue();
        _builder.Store.Current.TranslationFileOverride.ShouldBeNull();
    }

    [Fact]
    public void Save_WithOneQuoteOnly_KeepsItAndRefusesThePath()
    {
        // Arrange
        _builder.Files.AddGame(GameFolder);
        SettingsViewModel viewModel = Editing($"\"{GameFolder}", string.Empty);

        // Act
        bool saved = viewModel.Save();

        // Assert
        saved.ShouldBeFalse();
        _builder.SettingsFile.Contents.ShouldBeNull();
    }

    [Fact]
    public void Save_WithNoGameFolder_RefusesAndSaysWhatIsMissing()
    {
        // Arrange
        SettingsViewModel viewModel = Editing(string.Empty, string.Empty);

        // Act
        bool saved = viewModel.Save();

        // Assert
        saved.ShouldBeFalse();
        viewModel.ErrorText.ShouldBe(SettingsTexts.NoGameFolder);
        _builder.SettingsFile.Contents.ShouldBeNull();
    }

    [Fact]
    public void Save_WithAFolderWithoutTheGame_RefusesIt()
    {
        // Arrange
        SettingsViewModel viewModel = Editing(GameFolder, string.Empty);

        // Act
        bool saved = viewModel.Save();

        // Assert
        saved.ShouldBeFalse();
        viewModel.ErrorText.ShouldBe(SettingsTexts.NoGameIn(GameFolder));
        _builder.SettingsFile.Contents.ShouldBeNull();
    }

    [Fact]
    public void Save_WithARelativeFolder_RefusesIt()
    {
        // Arrange
        string relative = Path.Combine("Games", "LOTRO");
        _builder.Files.AddGame(relative);
        SettingsViewModel viewModel = Editing(relative, string.Empty);

        // Act
        bool saved = viewModel.Save();

        // Assert
        saved.ShouldBeFalse();
        _builder.SettingsFile.Contents.ShouldBeNull();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Save_WithATranslationFileThatIsNotThere_RefusesIt(bool relative)
    {
        // Arrange
        _builder.Files.AddGame(GameFolder);
        string path = relative ? Path.Combine("translations", "polish.txt") : TranslationFile;
        if (relative)
        {
            _builder.Files.Add(path);
        }

        SettingsViewModel viewModel = Editing(GameFolder, path);

        // Act
        bool saved = viewModel.Save();

        // Assert
        saved.ShouldBeFalse();
        viewModel.ErrorText.ShouldBe(SettingsTexts.TranslationFileMissingOnSave);
        _builder.SettingsFile.Contents.ShouldBeNull();
    }

    [Fact]
    public void Save_WhenTheFileCannotBeWritten_SaysSoAndStaysOpen()
    {
        // Arrange
        _builder.Files.AddGame(GameFolder);
        _builder.SettingsFile.WriteFailure = new UnauthorizedAccessException();
        SettingsViewModel viewModel = Editing(GameFolder, string.Empty);
        int closeRequests = 0;
        viewModel.CloseRequested += (_, _) => closeRequests++;

        // Act
        bool saved = viewModel.Save();

        // Assert
        saved.ShouldBeFalse();
        viewModel.ErrorText.ShouldBe(SettingsTexts.SaveFailed);
        closeRequests.ShouldBe(0);
    }

    [Fact]
    public void Save_AfterARefusal_ClearsTheError()
    {
        // Arrange
        SettingsViewModel viewModel = Editing(GameFolder, string.Empty);
        viewModel.Save();
        _builder.Files.AddGame(GameFolder);

        // Act
        bool saved = viewModel.Save();

        // Assert
        saved.ShouldBeTrue();
        viewModel.IsErrorVisible.ShouldBeFalse();
    }

    [Fact]
    public void Cancel_Always_AsksToCloseAndSavesNothing()
    {
        // Arrange
        _builder.Files.AddGame(GameFolder);
        SettingsViewModel viewModel = Editing(GameFolder, string.Empty);
        int closeRequests = 0;
        viewModel.CloseRequested += (_, _) => closeRequests++;

        // Act
        viewModel.CancelCommand.Execute(null);

        // Assert
        closeRequests.ShouldBe(1);
        _builder.Store.Current.ShouldBe(DesktopSettings.Default);
        _builder.SettingsFile.Contents.ShouldBeNull();
    }

    [Fact]
    public async Task BrowseGameFolderAsync_WithAPick_FillsTheField()
    {
        // Arrange
        SettingsViewModel viewModel = _builder.PickingFolder(GameFolder).Settings();

        // Act
        await viewModel.BrowseGameFolderAsync();

        // Assert
        viewModel.GameFolder.ShouldBe(GameFolder);
    }

    [Fact]
    public async Task BrowseGameFolderAsync_WhenThePlayerCancels_KeepsTheField()
    {
        // Arrange
        SettingsViewModel viewModel = _builder.PickingFolder(null).Settings();
        viewModel.GameFolder = GameFolder;

        // Act
        await viewModel.BrowseGameFolderAsync();

        // Assert
        viewModel.GameFolder.ShouldBe(GameFolder);
    }

    [Fact]
    public async Task BrowseGameFolderAsync_WhileADialogIsOpen_DisablesTheButtonsThatWouldOpenAnother()
    {
        // Arrange
        TaskCompletionSource<string?> dialog = new();
        _builder.Picker.PickGameFolderAsync().Returns(dialog.Task);
        SettingsViewModel viewModel = _builder.Settings();
        Task first = viewModel.BrowseGameFolderAsync();

        // Act
        (bool Folder, bool File, bool Save, bool Cancel) enabled = (
            viewModel.BrowseGameFolderCommand.CanExecute(null),
            viewModel.BrowseTranslationFileCommand.CanExecute(null),
            viewModel.SaveCommand.CanExecute(null),
            viewModel.CancelCommand.CanExecute(null));
        await viewModel.BrowseTranslationFileAsync();
        dialog.SetResult(GameFolder);
        await first;

        // Assert
        enabled.ShouldBe((false, false, false, true));
        await _builder.Picker.DidNotReceive().PickTranslationFileAsync();
        viewModel.GameFolder.ShouldBe(GameFolder);
        viewModel.SaveCommand.CanExecute(null).ShouldBeTrue();
    }

    [Fact]
    public async Task BrowseTranslationFileAsync_WithAPick_FillsTheField()
    {
        // Arrange
        _builder.Picker.PickTranslationFileAsync().Returns(TranslationFile);
        SettingsViewModel viewModel = _builder.Settings();

        // Act
        await viewModel.BrowseTranslationFileAsync();

        // Assert
        viewModel.TranslationFile.ShouldBe(TranslationFile);
    }

    [Fact]
    public async Task BrowseTranslationFileAsync_WhenThePickerThrows_SaysSo()
    {
        // Arrange
        _builder.Picker.PickTranslationFileAsync().Returns(Task.FromException<string?>(new InvalidOperationException("no window")));
        SettingsViewModel viewModel = _builder.Settings();

        // Act
        await viewModel.BrowseTranslationFileAsync();

        // Assert
        viewModel.ErrorText.ShouldBe(SettingsTexts.PickerFailed);
        viewModel.BrowseTranslationFileCommand.CanExecute(null).ShouldBeTrue();
    }

    [Fact]
    public void Save_WhileAnotherOperationHoldsTheGate_SavesNothingAndSaysWhy()
    {
        // Arrange: a patch is running, so the game folder must not change under it (#42).
        _builder.Files.AddGame(GameFolder);
        SettingsViewModel viewModel = Editing(GameFolder, string.Empty);
        _builder.Gate.TryEnter();

        // Act
        bool saved = viewModel.Save();

        // Assert: the button stays enabled, so a click shows this reason instead of doing nothing.
        saved.ShouldBeFalse();
        viewModel.ErrorText.ShouldBe("Trwa inna operacja. Zapisz, gdy się skończy.");
        viewModel.SaveCommand.CanExecute(null).ShouldBeTrue();
        _builder.SettingsFile.Contents.ShouldBeNull();
    }

    [Fact]
    public void Save_WhenTheGateIsFree_TakesItOnlyForTheSave()
    {
        // Arrange
        _builder.Files.AddGame(GameFolder);
        SettingsViewModel viewModel = Editing(GameFolder, string.Empty);
        List<bool> gateStates = [];
        _builder.Store.Saved += (_, _) => gateStates.Add(_builder.Gate.IsBusy);

        // Act
        bool saved = viewModel.Save();

        // Assert
        saved.ShouldBeTrue();
        gateStates.ShouldBe([true]);
        _builder.Gate.IsBusy.ShouldBeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void BrowseCommand_TheBrowseFaultsBeforeItsTry_WritesTheExceptionToTheLog(bool gameFolder)
    {
        // Arrange: a button's work is not awaited, so only Forget can log the fault (#1672).
        using CapturingLoggerFactory loggerFactory = new();
        _builder.SettingsLogger = new Logger<SettingsViewModel>(loggerFactory);
        SettingsViewModel viewModel = _builder.Settings();
        InvalidOperationException bug = new("a bug in a binding");
        DelegateCommand browse = gameFolder ? viewModel.BrowseGameFolderCommand : viewModel.BrowseTranslationFileCommand;
        browse.CanExecuteChanged += (_, _) => throw bug;

        // Act
        browse.Execute(null);

        // Assert
        loggerFactory.Entries.Where(entry => entry.Exception == bug).ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Error);
    }

    [Fact]
    public void AllowsUsageStatistics_ToggledDuringARunWithNoGameFolder_SavesAtOnce()
    {
        // Arrange: withdrawing must be as easy as giving, so neither the busy gate nor the folder check holds it (spec 0021).
        _builder.ConsentFile.Contents = ViewModelBuilder.ConsentJson(crashReports: true, usageStatistics: true);
        SettingsViewModel viewModel = _builder.Settings();
        viewModel.BeginEdit();
        _builder.Gate.TryEnter();

        // Act
        viewModel.AllowsUsageStatistics = false;

        // Assert
        _builder.Consent.AllowsUsageStatistics.ShouldBeFalse();
        _builder.Consent.AllowsCrashReports.ShouldBeTrue();
        _builder.ConsentFile.WriteCount.ShouldBe(1);
        viewModel.IsErrorVisible.ShouldBeFalse();
        _builder.SettingsFile.Contents.ShouldBeNull();
    }

    [Fact]
    public void AllowsCrashReports_AWriteThatFails_ShowsTheErrorWithAReport()
    {
        // Arrange
        SettingsViewModel viewModel = _builder.Settings();
        viewModel.BeginEdit();
        _builder.ConsentFile.WriteFailure = new IOException("the disk is full");

        // Act
        viewModel.AllowsCrashReports = true;

        // Assert
        viewModel.ErrorText.ShouldBe("Nie udało się zapisać zgody. Twój wybór działa do zamknięcia programu, a przy następnym uruchomieniu program zapyta o zgody od nowa.");
        viewModel.Report.EventText.ShouldContain("Consent.SaveFailed");
        viewModel.AllowsCrashReports.ShouldBeTrue();
    }

    [Fact]
    public void AllowsUsageStatistics_AWithdrawalWhoseWriteFails_DeletesTheAnswerAndSaysTheAppAsksAgain()
    {
        // Arrange: the player turns statistics off on a full disk (#1737).
        _builder.ConsentFile.Contents = ViewModelBuilder.ConsentJson(crashReports: false, usageStatistics: true);
        SettingsViewModel viewModel = _builder.Settings();
        viewModel.BeginEdit();
        _builder.ConsentFile.WriteFailure = new IOException("the disk is full");

        // Act
        viewModel.AllowsUsageStatistics = false;

        // Assert
        viewModel.ErrorText.ShouldBe(
            "Nie udało się zapisać zgody. Twój wybór działa do zamknięcia programu, a przy następnym uruchomieniu program zapyta o zgody od nowa.");
        _builder.ConsentFile.Contents.ShouldBeNull();
        _builder.Consent.AllowsUsageStatistics.ShouldBeFalse();
    }

    [Fact]
    public void AllowsUsageStatistics_AWithdrawalWhoseWriteAndDeleteFail_SaysTheOldChoiceComesBack()
    {
        // Arrange
        string onDisk = ViewModelBuilder.ConsentJson(crashReports: false, usageStatistics: true);
        _builder.ConsentFile.Contents = onDisk;
        SettingsViewModel viewModel = _builder.Settings();
        viewModel.BeginEdit();
        _builder.ConsentFile.WriteFailure = new IOException("held by another program");
        _builder.ConsentFile.DeleteFailure = new IOException("held by another program");

        // Act
        viewModel.AllowsUsageStatistics = false;

        // Assert: the answer on disk is what the next start reads.
        viewModel.ErrorText.ShouldBe(
            "Nie udało się zapisać zgody. Twój wybór działa do zamknięcia programu, a przy następnym uruchomieniu wróci poprzedni wybór.");
        viewModel.Report.EventText.ShouldContain("Consent.SaveFailed");
        _builder.ConsentFile.Contents.ShouldBe(onDisk);
        _builder.Consent.AllowsUsageStatistics.ShouldBeFalse();
    }

    [Fact]
    public void AllowsCrashReports_AWriteThatFailsThenOneThatWorks_TakesTheErrorAway()
    {
        // Arrange: the second write saves the whole answer, so the error about the first is no longer true.
        SettingsViewModel viewModel = _builder.Settings();
        viewModel.BeginEdit();
        _builder.ConsentFile.WriteFailure = new IOException("the disk is full");
        viewModel.AllowsCrashReports = true;
        _builder.ConsentFile.WriteFailure = null;

        // Act
        viewModel.AllowsUsageStatistics = true;

        // Assert
        viewModel.IsErrorVisible.ShouldBeFalse();
        viewModel.Report.IsVisible.ShouldBeFalse();
        _builder.ConsentFile.WriteCount.ShouldBe(1);
    }

    [Fact]
    public void AllowsCrashReports_AWriteThatWorksAfterAFailedSave_KeepsTheSaveError()
    {
        // Arrange: only an error about a consent goes when a consent write works.
        _builder.Files.AddGame(GameFolder);
        SettingsViewModel viewModel = Editing(GameFolder, string.Empty);
        _builder.SettingsFile.WriteFailure = new IOException("the disk is full");
        viewModel.Save();

        // Act
        viewModel.AllowsCrashReports = true;

        // Assert
        viewModel.ErrorText.ShouldBe("Nie udało się zapisać pliku ustawień. Zmiany działają do zamknięcia programu.");
    }

    [Fact]
    public void OpenPrivacyPolicy_OpensTheDesktopAppSectionThroughExplorer()
    {
        // Arrange
        SettingsViewModel viewModel = _builder.Settings();

        // Act
        viewModel.OpenPrivacyPolicyCommand.Execute(null);

        // Assert
        _builder.Explorer.Received(1).Open("https://auth.lotro-translator.pl/Account/PrivacyPolicy#desktop-app");
        viewModel.IsErrorVisible.ShouldBeFalse();
    }

    [Fact]
    public void OpenPrivacyPolicy_ExplorerDoesNotStart_ShowsTheAddressOnTheWindowsOwnLine()
    {
        // Arrange: the report panel stays hidden while there is no report, so its notice would show nothing.
        _builder.Explorer.Open(Arg.Any<string>()).Returns(false);
        SettingsViewModel viewModel = _builder.Settings();

        // Act
        viewModel.OpenPrivacyPolicyCommand.Execute(null);

        // Assert
        viewModel.ErrorText.ShouldBe("Nie udało się otworzyć: https://auth.lotro-translator.pl/Account/PrivacyPolicy#desktop-app");
        viewModel.IsErrorVisible.ShouldBeTrue();
    }

    [Fact]
    public void OpenPrivacyPolicy_AClickThatWorksAfterAFailedOne_TakesTheAddressAway()
    {
        // Arrange
        SettingsViewModel viewModel = _builder.Settings();
        _builder.Explorer.Open(Arg.Any<string>()).Returns(false);
        viewModel.OpenPrivacyPolicyCommand.Execute(null);
        _builder.Explorer.Open(Arg.Any<string>()).Returns(true);

        // Act
        viewModel.OpenPrivacyPolicyCommand.Execute(null);

        // Assert
        viewModel.IsErrorVisible.ShouldBeFalse();
    }

    [Fact]
    public void OpenPrivacyPolicy_TwoFailedClicksThenOneThatWorks_BringsBackTheEarlierError()
    {
        // Arrange: the second failed click must not take the link's own text for the error to bring back.
        SettingsViewModel viewModel = _builder.Settings();
        viewModel.BeginEdit();
        _builder.ConsentFile.WriteFailure = new IOException("the disk is full");
        viewModel.AllowsCrashReports = true;
        _builder.Explorer.Open(Arg.Any<string>()).Returns(false);
        viewModel.OpenPrivacyPolicyCommand.Execute(null);
        viewModel.OpenPrivacyPolicyCommand.Execute(null);
        _builder.Explorer.Open(Arg.Any<string>()).Returns(true);

        // Act
        viewModel.OpenPrivacyPolicyCommand.Execute(null);

        // Assert
        viewModel.ErrorText.ShouldBe("Nie udało się zapisać zgody. Twój wybór działa do zamknięcia programu, a przy następnym uruchomieniu program zapyta o zgody od nowa.");
    }

    [Fact]
    public void OpenPrivacyPolicy_AClickThatWorks_KeepsAnErrorThatIsNotTheLinks()
    {
        // Arrange
        SettingsViewModel viewModel = _builder.Settings();
        viewModel.BeginEdit();
        _builder.ConsentFile.WriteFailure = new IOException("the disk is full");
        viewModel.AllowsCrashReports = true;

        // Act
        viewModel.OpenPrivacyPolicyCommand.Execute(null);

        // Assert
        viewModel.ErrorText.ShouldBe("Nie udało się zapisać zgody. Twój wybór działa do zamknięcia programu, a przy następnym uruchomieniu program zapyta o zgody od nowa.");
        viewModel.Report.IsVisible.ShouldBeTrue();
    }

    [Fact]
    public void OpenPrivacyPolicy_AFailedClickThenOneThatWorks_BringsBackTheEarlierErrorWithItsReport()
    {
        // Arrange: a failed consent write, with its report offer on screen.
        SettingsViewModel viewModel = _builder.Settings();
        viewModel.BeginEdit();
        _builder.ConsentFile.WriteFailure = new IOException("the disk is full");
        viewModel.AllowsCrashReports = true;
        _builder.Explorer.Open(Arg.Any<string>()).Returns(false);
        viewModel.OpenPrivacyPolicyCommand.Execute(null);
        bool reportKeptMeanwhile = viewModel.Report.IsVisible;
        _builder.Explorer.Open(Arg.Any<string>()).Returns(true);

        // Act
        viewModel.OpenPrivacyPolicyCommand.Execute(null);

        // Assert
        reportKeptMeanwhile.ShouldBeTrue();
        viewModel.ErrorText.ShouldBe("Nie udało się zapisać zgody. Twój wybór działa do zamknięcia programu, a przy następnym uruchomieniu program zapyta o zgody od nowa.");
        viewModel.Report.IsVisible.ShouldBeTrue();
    }

    [Fact]
    public void BeginEdit_WithAnAnswerInUse_ShowsBothSwitchesAsAnswered()
    {
        // Arrange
        _builder.ConsentFile.Contents = ViewModelBuilder.ConsentJson(crashReports: false, usageStatistics: true);
        SettingsViewModel viewModel = _builder.Settings();
        List<string?> changed = [];
        viewModel.PropertyChanged += (_, e) => changed.Add(e.PropertyName);

        // Act
        viewModel.BeginEdit();

        // Assert
        viewModel.AllowsCrashReports.ShouldBeFalse();
        viewModel.AllowsUsageStatistics.ShouldBeTrue();
        changed.ShouldContain(nameof(SettingsViewModel.AllowsCrashReports));
        changed.ShouldContain(nameof(SettingsViewModel.AllowsUsageStatistics));
    }

    [Fact]
    public void Cancel_AfterASwitchWasToggled_LeavesTheSwitchSaved()
    {
        // Arrange
        SettingsViewModel viewModel = _builder.Settings();
        viewModel.BeginEdit();
        viewModel.AllowsCrashReports = true;

        // Act
        viewModel.Cancel();

        // Assert
        _builder.Consent.AllowsCrashReports.ShouldBeTrue();
    }

    [Fact]
    public void Save_TheSwitchTurnedOff_SavesItWithTheOtherFields()
    {
        // Arrange
        _builder.Files.AddGame(GameFolder);
        SettingsViewModel viewModel = Editing(GameFolder, string.Empty);
        viewModel.TranslationEnabled = false;

        // Act
        viewModel.SaveCommand.Execute(null);

        // Assert
        _builder.Store.Current.ShouldBe(new DesktopSettings(GameFolder, null, TranslationEnabled: false));
    }

    [Fact]
    public void Cancel_AfterTheSwitchWasTurnedOff_KeepsItOn()
    {
        // Arrange
        _builder.Files.AddGame(GameFolder);
        _builder.Store.Save(new DesktopSettings(GameFolder, null));
        SettingsViewModel viewModel = _builder.Settings();
        viewModel.BeginEdit();
        viewModel.TranslationEnabled = false;

        // Act
        viewModel.CancelCommand.Execute(null);
        viewModel.BeginEdit();

        // Assert
        _builder.Store.Current.TranslationEnabled.ShouldBeTrue();
        viewModel.TranslationEnabled.ShouldBeTrue();
    }

    [Fact]
    public void Save_WithOnlyTheGameFileACleanStartSetAside_SavesTheFolder()
    {
        // Arrange: the launcher has not made the new file yet, and the folder is still the game's (spec 0022).
        _builder.Files.Add(Path.Combine(GameFolder, DatFileConstants.SetAsideDatFileName));
        SettingsViewModel viewModel = Editing(GameFolder, string.Empty);

        // Act
        bool saved = viewModel.Save();

        // Assert
        saved.ShouldBeTrue();
        _builder.Store.Current.GameFolder.ShouldBe(GameFolder);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void TranslationEnabled_InTheWindow_ShowsTheRepairButtonOnlyWhenOn(bool translationEnabled, bool expected)
    {
        // Arrange
        SettingsViewModel viewModel = _builder.Settings();

        // Act
        viewModel.TranslationEnabled = translationEnabled;

        // Assert
        viewModel.IsRepairVisible.ShouldBe(expected);
    }

    [Fact]
    public void RepairTexts_ASavedGame_RequestsItsCleanStartAtOnceAndOffersItsWithdrawal()
    {
        // Arrange
        _builder.Files.AddGame(GameFolder);
        _builder.Store.Save(new DesktopSettings(GameFolder, null));
        DesktopPatchFiles savedGame = new(ViewModelBuilder.Rooted("Saved", "polish.txt"), ViewModelBuilder.Rooted("Saved", "version.txt"));
        _builder.Workspace.FilesFor(Path.Combine(GameFolder, DatFileConstants.DatFileName)).Returns(savedGame);
        GivenMarkersThatFollowTheRequests(isRequested: false);
        SettingsViewModel viewModel = _builder.Settings();
        viewModel.BeginEdit();

        // Act
        viewModel.RepairTextsCommand.Execute(null);

        // Assert: „Anuluj” cannot undo it, and a second request is not offered; its withdrawal is (owner decision of 2026-12-15).
        _builder.CleanStartFiles.Received(1).RequestCleanStart(savedGame);
        viewModel.RepairStatusText.ShouldBe(SettingsTexts.RepairRequested);
        viewModel.IsRepairRequested.ShouldBeTrue();
        viewModel.RepairTextsCommand.CanExecute(null).ShouldBeFalse();
        viewModel.WithdrawRepairCommand.CanExecute(null).ShouldBeTrue();
    }

    [Fact]
    public void BeginEdit_ARequestWaiting_OffersItsWithdrawalInsteadOfASecondRequest()
    {
        // Arrange
        _builder.Files.AddGame(GameFolder);
        _builder.Store.Save(new DesktopSettings(GameFolder, null));
        _builder.CleanStartFiles.ReadMarks(Arg.Any<DesktopPatchFiles>()).Returns(new CleanStartMarks(IsRequested: true, IsClean: false));
        SettingsViewModel viewModel = _builder.Settings();

        // Act
        viewModel.BeginEdit();

        // Assert
        viewModel.IsRepairRequested.ShouldBeTrue();
        viewModel.RepairStatusText.ShouldBe(SettingsTexts.RepairRequested);
        viewModel.RepairTextsCommand.CanExecute(null).ShouldBeFalse();
        viewModel.WithdrawRepairCommand.CanExecute(null).ShouldBeTrue();
    }

    [Fact]
    public void BeginEdit_ARequestWaitingWithTheGameFileSetAside_OffersNoWithdrawal()
    {
        // Arrange: one „Graj” set the game file aside; only the next „Graj”'s settle may go on.
        _builder.Files.AddGame(GameFolder);
        _builder.Files.Add(Path.Combine(GameFolder, DatFileConstants.SetAsideDatFileName));
        _builder.Store.Save(new DesktopSettings(GameFolder, null));
        _builder.CleanStartFiles.ReadMarks(Arg.Any<DesktopPatchFiles>()).Returns(new CleanStartMarks(IsRequested: true, IsClean: false));
        SettingsViewModel viewModel = _builder.Settings();

        // Act
        viewModel.BeginEdit();

        // Assert
        viewModel.IsRepairRequested.ShouldBeTrue();
        viewModel.WithdrawRepairCommand.CanExecute(null).ShouldBeFalse();
        viewModel.RepairTextsCommand.CanExecute(null).ShouldBeFalse();
    }

    [Fact]
    public void BeginEdit_AGameFileThatIsAlreadyTheLaunchersCleanOne_OffersNoRepair()
    {
        // Arrange: the switch was off and a clean start ended; the next „Graj” with the switch on patches from zero.
        _builder.Files.AddGame(GameFolder);
        _builder.Store.Save(new DesktopSettings(GameFolder, null, TranslationEnabled: false));
        _builder.CleanStartFiles.ReadMarks(Arg.Any<DesktopPatchFiles>()).Returns(new CleanStartMarks(IsRequested: false, IsClean: true));
        SettingsViewModel viewModel = _builder.Settings();

        // Act
        viewModel.BeginEdit();

        // Assert
        viewModel.RepairTextsCommand.CanExecute(null).ShouldBeFalse();
    }

    [Fact]
    public void BeginEdit_AGameFileSetAside_OffersNoRepair()
    {
        // Arrange: the switch was off and one „Graj” set the game file aside; the launcher's new file is not settled yet.
        _builder.Files.AddGame(GameFolder);
        _builder.Files.Add(Path.Combine(GameFolder, DatFileConstants.SetAsideDatFileName));
        _builder.Store.Save(new DesktopSettings(GameFolder, null, TranslationEnabled: false));
        SettingsViewModel viewModel = _builder.Settings();

        // Act
        viewModel.BeginEdit();

        // Assert
        viewModel.RepairTextsCommand.CanExecute(null).ShouldBeFalse();
    }

    [Fact]
    public void RepairTexts_TheSavedGameIsGoneSinceTheWindowOpened_SaysSo()
    {
        // Arrange
        string gameFile = Path.Combine(GameFolder, DatFileConstants.DatFileName);
        _builder.Files.Add(gameFile);
        _builder.Store.Save(new DesktopSettings(GameFolder, null));
        SettingsViewModel viewModel = _builder.Settings();
        viewModel.BeginEdit();
        _builder.Files.Remove(gameFile);

        // Act
        viewModel.RepairTextsCommand.Execute(null);

        // Assert
        viewModel.ErrorText.ShouldBe(SettingsTexts.NoGameIn(GameFolder));
        _builder.CleanStartFiles.DidNotReceive().RequestCleanStart(Arg.Any<DesktopPatchFiles>());
    }

    [Fact]
    public void BeginEdit_NoSavedGame_OffersNoRepair()
    {
        // Arrange
        SettingsViewModel viewModel = _builder.Settings();

        // Act
        viewModel.BeginEdit();

        // Assert
        viewModel.RepairTextsCommand.CanExecute(null).ShouldBeFalse();
    }

    [Fact]
    public void RepairTexts_DuringARun_RequestsNothingAndSaysWhy()
    {
        // Arrange
        _builder.Files.AddGame(GameFolder);
        _builder.Store.Save(new DesktopSettings(GameFolder, null));
        SettingsViewModel viewModel = _builder.Settings();
        viewModel.BeginEdit();
        _builder.Gate.TryEnter();

        // Act
        viewModel.RepairTextsCommand.Execute(null);

        // Assert
        viewModel.ErrorText.ShouldBe(SettingsTexts.RepairBusy);
        _builder.CleanStartFiles.DidNotReceive().RequestCleanStart(Arg.Any<DesktopPatchFiles>());
    }

    [Fact]
    public void RepairTexts_TheGameFileWasSetAsideSinceTheWindowOpened_RequestsNothingAndSaysWhy()
    {
        // Arrange: the window opened during a run that then set the game file aside.
        _builder.Files.AddGame(GameFolder);
        _builder.Store.Save(new DesktopSettings(GameFolder, null));
        SettingsViewModel viewModel = _builder.Settings();
        viewModel.BeginEdit();
        _builder.Files.Add(Path.Combine(GameFolder, DatFileConstants.SetAsideDatFileName));

        // Act
        viewModel.RepairTextsCommand.Execute(null);

        // Assert
        viewModel.ErrorText.ShouldBe(SettingsTexts.RepairWhileSetAside);
        viewModel.RepairTextsCommand.CanExecute(null).ShouldBeFalse();
        _builder.CleanStartFiles.DidNotReceive().RequestCleanStart(Arg.Any<DesktopPatchFiles>());
    }

    [Fact]
    public void RepairTexts_TheGameFileWasMarkedCleanSinceTheWindowOpened_RequestsNothingWithNoError()
    {
        // Arrange: only a marker written by another program gets here, because the window is a dialog over „Graj”.
        _builder.Files.AddGame(GameFolder);
        _builder.Store.Save(new DesktopSettings(GameFolder, null));
        bool clean = false;
        _builder.CleanStartFiles.ReadMarks(Arg.Any<DesktopPatchFiles>()).Returns(_ => new CleanStartMarks(IsRequested: false, clean));
        SettingsViewModel viewModel = _builder.Settings();
        viewModel.BeginEdit();
        clean = true;

        // Act
        viewModel.RepairTextsCommand.Execute(null);

        // Assert
        viewModel.ErrorText.ShouldBeNull();
        viewModel.RepairTextsCommand.CanExecute(null).ShouldBeFalse();
        _builder.CleanStartFiles.DidNotReceive().RequestCleanStart(Arg.Any<DesktopPatchFiles>());
    }

    [Fact]
    public void RepairTextsCommand_WhileAReportIsOnItsWay_IsOff()
    {
        // Arrange
        _builder.Files.AddGame(GameFolder);
        _builder.Store.Save(new DesktopSettings(GameFolder, null));
        _builder.CleanStartFiles.RequestCleanStart(Arg.Any<DesktopPatchFiles>())
            .Returns(Result.Failure(DomainErrors.CleanStart.AccessDenied(ViewModelBuilder.WorkingTranslationFilePath, "denied")));
        TaskCompletionSource<Result> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _builder.SendReportHandler.Handle(Arg.Any<SendErrorReportCommand>(), Arg.Any<CancellationToken>())
            .Returns(_ => new ValueTask<Result>(answer.Task));
        SettingsViewModel viewModel = _builder.Settings();
        viewModel.BeginEdit();
        viewModel.RepairTextsCommand.Execute(null);

        // Act
        viewModel.Report.SendCommand.Execute(null);
        bool canRepair = viewModel.RepairTextsCommand.CanExecute(null);
        answer.SetResult(Result.Success());

        // Assert
        canRepair.ShouldBeFalse();
    }

    [Fact]
    public void RepairTexts_TheRequestCannotBeWritten_OffersAReport()
    {
        // Arrange
        _builder.Files.AddGame(GameFolder);
        _builder.Store.Save(new DesktopSettings(GameFolder, null));
        _builder.CleanStartFiles.RequestCleanStart(Arg.Any<DesktopPatchFiles>())
            .Returns(Result.Failure(DomainErrors.CleanStart.FileSystemError(ViewModelBuilder.WorkingTranslationFilePath, "disk full")));
        SettingsViewModel viewModel = _builder.Settings();
        viewModel.BeginEdit();

        // Act
        viewModel.RepairTextsCommand.Execute(null);

        // Assert
        viewModel.ErrorText.ShouldBe(SettingsTexts.RepairFailed);
        viewModel.Report.IsVisible.ShouldBeTrue();
        viewModel.RepairStatusText.ShouldBeNull();
    }

    [Fact]
    public void WithdrawRepair_ARequestWaiting_DropsItAndOffersTheRepairAgain()
    {
        // Arrange
        _builder.Files.AddGame(GameFolder);
        _builder.Store.Save(new DesktopSettings(GameFolder, null));
        DesktopPatchFiles savedGame = new(ViewModelBuilder.Rooted("Saved", "polish.txt"), ViewModelBuilder.Rooted("Saved", "version.txt"));
        _builder.Workspace.FilesFor(Path.Combine(GameFolder, DatFileConstants.DatFileName)).Returns(savedGame);
        GivenMarkersThatFollowTheRequests(isRequested: true);
        SettingsViewModel viewModel = _builder.Settings();
        viewModel.BeginEdit();

        // Act
        viewModel.WithdrawRepairCommand.Execute(null);

        // Assert
        _builder.CleanStartFiles.Received(1).WithdrawCleanStart(savedGame);
        viewModel.RepairStatusText.ShouldBe(SettingsTexts.RepairWithdrawn);
        viewModel.IsRepairRequested.ShouldBeFalse();
        viewModel.RepairTextsCommand.CanExecute(null).ShouldBeTrue();
        viewModel.WithdrawRepairCommand.CanExecute(null).ShouldBeFalse();
    }

    [Fact]
    public void WithdrawRepair_DuringARun_DropsNothingAndSaysWhy()
    {
        // Arrange
        _builder.Files.AddGame(GameFolder);
        _builder.Store.Save(new DesktopSettings(GameFolder, null));
        _builder.CleanStartFiles.ReadMarks(Arg.Any<DesktopPatchFiles>()).Returns(new CleanStartMarks(IsRequested: true, IsClean: false));
        SettingsViewModel viewModel = _builder.Settings();
        viewModel.BeginEdit();
        _builder.Gate.TryEnter();

        // Act
        viewModel.WithdrawRepairCommand.Execute(null);

        // Assert
        viewModel.ErrorText.ShouldBe(SettingsTexts.RepairBusy);
        _builder.CleanStartFiles.DidNotReceive().WithdrawCleanStart(Arg.Any<DesktopPatchFiles>());
    }

    [Fact]
    public void WithdrawRepair_TheGameFileWasSetAsideSinceTheWindowOpened_DropsNothingAndSaysItIsTooLate()
    {
        // Arrange
        _builder.Files.AddGame(GameFolder);
        _builder.Store.Save(new DesktopSettings(GameFolder, null));
        _builder.CleanStartFiles.ReadMarks(Arg.Any<DesktopPatchFiles>()).Returns(new CleanStartMarks(IsRequested: true, IsClean: false));
        SettingsViewModel viewModel = _builder.Settings();
        viewModel.BeginEdit();
        _builder.Files.Add(Path.Combine(GameFolder, DatFileConstants.SetAsideDatFileName));

        // Act
        viewModel.WithdrawRepairCommand.Execute(null);

        // Assert
        viewModel.ErrorText.ShouldBe(SettingsTexts.RepairWithdrawTooLate);
        viewModel.WithdrawRepairCommand.CanExecute(null).ShouldBeFalse();
        _builder.CleanStartFiles.DidNotReceive().WithdrawCleanStart(Arg.Any<DesktopPatchFiles>());
    }

    [Fact]
    public void WithdrawRepair_TheSavedGameIsGoneSinceTheWindowOpened_SaysSo()
    {
        // Arrange
        string gameFile = Path.Combine(GameFolder, DatFileConstants.DatFileName);
        _builder.Files.Add(gameFile);
        _builder.Store.Save(new DesktopSettings(GameFolder, null));
        _builder.CleanStartFiles.ReadMarks(Arg.Any<DesktopPatchFiles>()).Returns(new CleanStartMarks(IsRequested: true, IsClean: false));
        SettingsViewModel viewModel = _builder.Settings();
        viewModel.BeginEdit();
        _builder.Files.Remove(gameFile);

        // Act
        viewModel.WithdrawRepairCommand.Execute(null);

        // Assert
        viewModel.ErrorText.ShouldBe(SettingsTexts.NoGameIn(GameFolder));
        viewModel.WithdrawRepairCommand.CanExecute(null).ShouldBeFalse();
        _builder.CleanStartFiles.DidNotReceive().WithdrawCleanStart(Arg.Any<DesktopPatchFiles>());
    }

    [Fact]
    public void WithdrawRepair_TheRequestCannotBeDeleted_OffersAReportAndKeepsTheWithdrawal()
    {
        // Arrange
        _builder.Files.AddGame(GameFolder);
        _builder.Store.Save(new DesktopSettings(GameFolder, null));
        _builder.CleanStartFiles.ReadMarks(Arg.Any<DesktopPatchFiles>()).Returns(new CleanStartMarks(IsRequested: true, IsClean: false));
        _builder.CleanStartFiles.WithdrawCleanStart(Arg.Any<DesktopPatchFiles>())
            .Returns(Result.Failure(DomainErrors.CleanStart.AccessDenied(ViewModelBuilder.WorkingTranslationFilePath, "denied")));
        SettingsViewModel viewModel = _builder.Settings();
        viewModel.BeginEdit();

        // Act
        viewModel.WithdrawRepairCommand.Execute(null);

        // Assert
        viewModel.ErrorText.ShouldBe(SettingsTexts.RepairWithdrawFailed);
        viewModel.Report.IsVisible.ShouldBeTrue();
        viewModel.IsRepairRequested.ShouldBeTrue();
        viewModel.WithdrawRepairCommand.CanExecute(null).ShouldBeTrue();
    }

    [Fact]
    public void WithdrawRepair_TheRequestIsGoneSinceTheWindowOpened_OffersTheRepairWithNoError()
    {
        // Arrange: only a marker deleted by hand gets here, because the window is a dialog over „Graj”.
        _builder.Files.AddGame(GameFolder);
        _builder.Store.Save(new DesktopSettings(GameFolder, null));
        bool requested = true;
        _builder.CleanStartFiles.ReadMarks(Arg.Any<DesktopPatchFiles>()).Returns(_ => new CleanStartMarks(requested, IsClean: false));
        SettingsViewModel viewModel = _builder.Settings();
        viewModel.BeginEdit();
        requested = false;

        // Act
        viewModel.WithdrawRepairCommand.Execute(null);

        // Assert
        viewModel.ErrorText.ShouldBeNull();
        viewModel.RepairStatusText.ShouldBeNull();
        viewModel.IsRepairRequested.ShouldBeFalse();
        viewModel.RepairTextsCommand.CanExecute(null).ShouldBeTrue();
        _builder.CleanStartFiles.DidNotReceive().WithdrawCleanStart(Arg.Any<DesktopPatchFiles>());
    }

    [Fact]
    public void WithdrawRepairCommand_WhileAReportIsOnItsWay_IsOff()
    {
        // Arrange
        _builder.Files.AddGame(GameFolder);
        _builder.Store.Save(new DesktopSettings(GameFolder, null));
        _builder.CleanStartFiles.ReadMarks(Arg.Any<DesktopPatchFiles>()).Returns(new CleanStartMarks(IsRequested: true, IsClean: false));
        _builder.CleanStartFiles.WithdrawCleanStart(Arg.Any<DesktopPatchFiles>())
            .Returns(Result.Failure(DomainErrors.CleanStart.AccessDenied(ViewModelBuilder.WorkingTranslationFilePath, "denied")));
        TaskCompletionSource<Result> answer = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _builder.SendReportHandler.Handle(Arg.Any<SendErrorReportCommand>(), Arg.Any<CancellationToken>())
            .Returns(_ => new ValueTask<Result>(answer.Task));
        SettingsViewModel viewModel = _builder.Settings();
        viewModel.BeginEdit();
        viewModel.WithdrawRepairCommand.Execute(null);

        // Act
        viewModel.Report.SendCommand.Execute(null);
        bool canWithdraw = viewModel.WithdrawRepairCommand.CanExecute(null);
        answer.SetResult(Result.Success());

        // Assert
        canWithdraw.ShouldBeFalse();
    }

    private SettingsViewModel Editing(string gameFolder, string translationFile)
    {
        SettingsViewModel viewModel = _builder.Settings();
        viewModel.BeginEdit();
        viewModel.GameFolder = gameFolder;
        viewModel.TranslationFile = translationFile;
        return viewModel;
    }

    /// <summary>The markers say what the last request or withdrawal left, as the real files do.</summary>
    private void GivenMarkersThatFollowTheRequests(bool isRequested)
    {
        bool requested = isRequested;
        _builder.CleanStartFiles.ReadMarks(Arg.Any<DesktopPatchFiles>()).Returns(_ => new CleanStartMarks(requested, IsClean: false));
        _builder.CleanStartFiles.RequestCleanStart(Arg.Any<DesktopPatchFiles>()).Returns(_ =>
        {
            requested = true;
            return Result.Success();
        });
        _builder.CleanStartFiles.WithdrawCleanStart(Arg.Any<DesktopPatchFiles>()).Returns(_ =>
        {
            requested = false;
            return Result.Success();
        });
    }
}

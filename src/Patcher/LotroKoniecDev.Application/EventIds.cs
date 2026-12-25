namespace LotroKoniecDev.Application;

/// <summary>
/// Event ID ranges: TranslationSystem 1000-1999, AuthSystem 2000-2999, Shared 3000-3999,
/// Hateoas 4000-4999, Patcher 5000-5999 (Application 5000-5499, Infrastructure 5500-5999).
/// </summary>
internal static class EventIds
{
    // Update Checking (5000–5099)
    public const int ForumFetchFailed = 5000;
    public const int ForumVersionParseFailed = 5001;

    // Game Launching (5100–5199)
    public const int LaunchStarted = 5100;
    public const int LaunchDatFilePath = 5101;
    public const int LaunchTranslationFilePath = 5102;
    public const int LaunchGameVersionFilePath = 5103;
    public const int LaunchBlockedGameAlreadyRunning = 5104;
    public const int LaunchComputingTranslationHash = 5105;
    public const int LaunchComputeHashFailed = 5106;
    public const int LaunchCurrentTranslationHash = 5107;
    public const int LaunchReadingStoredVersion = 5108;
    public const int LaunchReadStoredVersionFailed = 5109;
    public const int LaunchStoredVersionInfo = 5110;
    public const int LaunchTranslationChangeEvaluated = 5111;
    public const int LaunchPatchingTranslationChanged = 5112;
    public const int LaunchApplyTranslationsFailed = 5113;
    public const int LaunchTranslationsPatched = 5114;
    public const int LaunchReadingDatVnum = 5115;
    public const int LaunchReadVersionFailed = 5116;
    public const int LaunchDatVnumRead = 5117;
    public const int LaunchSaveVersionFailed = 5118;
    public const int LaunchVersionSaved = 5119;
    public const int LaunchSkippedTranslationUnchanged = 5120;
    public const int LaunchStartingGame = 5121;
    public const int LaunchGameLaunchFailed = 5122;
    public const int LaunchLauncherStarted = 5123;
    public const int LaunchEnded = 5124;
    public const int LaunchPatchWarning = 5125;
    public const int LaunchWipeSnapshotUnreadable = 5126;
    public const int LaunchWipeNoSnapshot = 5127;
    public const int LaunchWipeDatUnreadable = 5128;
    public const int LaunchWipeDatListsNoTextSubFiles = 5129;
    public const int LaunchWipeNotDetected = 5130;
    public const int LaunchWipeDetected = 5131;
    public const int LaunchRepairingWipedSubFiles = 5132;
    public const int LaunchRepairFailed = 5133;
    public const int LaunchWipedSubFilesRepaired = 5134;
    public const int LaunchWipeSnapshotEmpty = 5135;
    public const int LaunchStoredHashCleared = 5136;
    public const int LaunchClearStoredHashFailed = 5137;
    public const int LaunchNothingAppliedHashNotRecorded = 5138;

    // Clean start (5150–5169, inside the game launching range: „Graj” runs it, spec 0022)
    public const int CleanStartNoNewFile = 5150;
    public const int CleanStartNotFinished = 5151;
    public const int CleanStartNewFileBroken = 5152;
    public const int CleanStartSettled = 5153;
    public const int CleanStartOldFileKept = 5154;
    public const int CleanStartLauncherOnly = 5155;
    public const int EnglishRestored = 5156;
    public const int CleanStartSnapshotUnusable = 5157;
    public const int CleanStartStoppedWriteNotFinished = 5158;

    // Game fonts (5170–5189, inside the game launching range: every launch runs the font step, ADR-0083)
    public const int FontsCannotRead = 5170;
    public const int FontsNothingListed = 5171;
    public const int FontsRequiredRecordMissing = 5172;
    public const int FontsRecordNotRead = 5173;
    public const int FontsNumbersLeftAlone = 5174;
    public const int FontsCannotWrite = 5175;
    public const int FontsRecordNotWritten = 5176;
    public const int FontsRecordLost = 5177;
    public const int FontsNotSaved = 5178;
    public const int FontsReplaced = 5179;
    public const int FontsStepThrew = 5180;
    public const int FontsNothingToReplace = 5181;

    // Translation File Syncing (5200–5299)
    public const int TranslationFileEndpointFallbackToCache = 5200;
    public const int TranslationFileEndpointHintNotPersisted = 5201;
    public const int TranslationFileOverSizeLimit = 5202;

    // App Updating (5300–5399)
    public const int AppUpdateAvailable = 5300;
    public const int AppUpdateCheckFailed = 5301;
    public const int AppUpdateHostRefused = 5302;
    public const int AppUpdateDownloadHostRefused = 5303;
    public const int AppUpdateHashMismatch = 5304;
    public const int AppUpdateInstallerStarted = 5305;
    public const int AppUpdateInstallerNotStarted = 5306;
    public const int AppUpdateChecksumFileInvalid = 5307;
    public const int AppUpdateSignatureInvalid = 5308;
    public const int AppUpdateInstallerFailed = 5309;
    public const int AppUpdateSkipped = 5310;
    public const int AppUpdateInstalled = 5311;
    public const int AppUpdateRecordProblem = 5312;
    public const int AppUpdateRecordNotWritten = 5313;
    public const int AppUpdateUnfinishedInstall = 5314;
    public const int AppUpdateReinstalling = 5315;
    public const int AppUpdateRunningCopy = 5316;
    public const int AppUpdateRunningCopyUnknown = 5317;

    // Error Reporting (5400–5449)
    public const int ErrorReportSent = 5400;
    public const int ErrorReportNotSent = 5401;

    // Usage statistics (5410–5419, inside the error reporting range: the same Sentry project)
    public const int UsageSessionSent = 5410;
    public const int UsageSessionNotSent = 5411;
    public const int UsageSessionFileProblem = 5412;
    public const int UsageSessionSendThrew = 5413;

    // Game Folder Access (5450–5499)
    public const int GameFolderGameFileNotHeld = 5450;
    public const int GameFolderRefused = 5451;
    public const int GameFolderGrantDeclined = 5452;
    public const int GameFolderGrantEnded = 5453;
    public const int GameFolderTreeUnreadable = 5454;
}

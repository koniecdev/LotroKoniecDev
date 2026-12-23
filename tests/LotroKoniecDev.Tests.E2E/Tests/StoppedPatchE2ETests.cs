using LotroKoniecDev.Application.Parsers;
using LotroKoniecDev.Domain.Models;

namespace LotroKoniecDev.Tests.E2E.Tests;

/// <summary>
/// A patch that is killed loses no text (#1800, ADR-0085), proven with the real library on the real DAT.
/// Every test makes its own copy of the DAT: a killed patch or a changed folder leaves a copy that no
/// other test can use.
/// </summary>
[Collection("E2E")]
public sealed class StoppedPatchE2ETests
{
    /// <summary>Long enough to make the DAT grow when every text gets it, which is the sign of <see cref="ChangesOf"/>.</summary>
    private const string AddedText = " – dopisane przez test";

    private const string JournalSuffix = ".jrnl";

    private readonly E2ETestFixture _fixture;

    [SkippableFact]
    public async Task Patch_KilledBeforeTheGameFileChanges_ShouldKeepEveryOldTextAndPatchAgain()
    {
        Skip.If(!_fixture.IsDatFileAvailable, "DAT file not found in TestData/");

        string datPath = CreateDatCopy();
        string workDir = Path.GetDirectoryName(datPath)!;

        try
        {
            // Arrange
            string translationsPath = WriteTranslationOfEveryText(workDir);
            string exportPath = Path.Combine(workDir, "after.txt");

            // Act: the library writes its journal before it changes the DAT.
            await _fixture.RunCliAndKillAsync(
                $"patch \"{translationsPath}\" -d \"{datPath}\"", workDir, () => File.Exists(datPath + JournalSuffix));
            bool isJournalLeft = File.Exists(datPath + JournalSuffix);
            bool isDatUnchanged = await HaveSameBytesAsync(datPath, _fixture.DatFilePath);
            CliResult secondPatch = await _fixture.RunCliAsync(
                $"patch \"{translationsPath}\" -d \"{datPath}\"", workingDirectory: workDir);
            await _fixture.RunCliAsync($"export -d \"{datPath}\" -o \"{exportPath}\"", workingDirectory: workDir);

            // Assert
            isJournalLeft.ShouldBeTrue("the kill must come while the journal is there, or this proves nothing");
            isDatUnchanged.ShouldBeTrue("a patch killed before the DAT changes must leave it as it was");
            secondPatch.ExitCode.ShouldBe(
                (int)CliExitCode.Success, $"the left journal must not block a patch. stdout: {secondPatch.Stdout}");
            CompareRows(translationsPath, exportPath).ShouldBe((0, 0));
        }
        finally
        {
            _fixture.DeleteTempDir(workDir);
        }
    }

    [SkippableFact]
    public async Task Export_AfterAPatchKilledWhileTheGameFileChanges_ShouldFindEveryNewText()
    {
        Skip.If(!_fixture.IsDatFileAvailable, "DAT file not found in TestData/");

        string datPath = CreateDatCopy();
        string workDir = Path.GetDirectoryName(datPath)!;

        try
        {
            // Arrange
            string translationsPath = WriteTranslationOfEveryText(workDir);
            string exportPath = Path.Combine(workDir, "after.txt");
            await _fixture.RunCliAndKillAsync(
                $"patch \"{translationsPath}\" -d \"{datPath}\"", workDir, ChangesOf(datPath));
            HasStoppedWrite(datPath).ShouldBeTrue("precondition: the kill must leave a half-changed DAT");

            // Act
            CliResult export = await _fixture.RunCliAsync(
                $"export -d \"{datPath}\" -o \"{exportPath}\"", workingDirectory: workDir);

            // Assert
            export.ExitCode.ShouldBe((int)CliExitCode.Success, $"stdout: {export.Stdout}");
            CompareRows(translationsPath, exportPath).ShouldBe((0, 0));
            HasStoppedWrite(datPath).ShouldBeFalse();
        }
        finally
        {
            _fixture.DeleteTempDir(workDir);
        }
    }

    /// <summary>
    /// The folder of a player who chose „Tylko plik z tekstami gry” (spec 0016). <c>patch</c> refuses such a
    /// folder, so <c>launch</c> writes the texts here. It then fails, because the copy has no game launcher.
    /// </summary>
    [SkippableFact]
    public async Task Launch_AFolderThatRefusesNewFiles_ShouldStillWriteThePolishTexts()
    {
        Skip.If(!_fixture.IsDatFileAvailable, "DAT file not found in TestData/");

        string datPath = CreateDatCopy();
        string gameDir = Path.GetDirectoryName(datPath)!;
        string workDir = _fixture.CreateTempDir();

        try
        {
            // Arrange: "everyone" may not add a file to this one folder. The rights on the DAT stay as they are.
            string translationsPath = Path.Combine(workDir, "polish.txt");
            File.Copy(_fixture.TranslationsPolishPath, translationsPath);
            string exportPath = Path.Combine(workDir, "after.txt");
            int aclExitCode = await E2ETestFixture.RunIcaclsAsync($"\"{gameDir}\" /deny *S-1-1-0:(WD)");
            aclExitCode.ShouldBe(0, "the test could not set up its own ACL");
            Should.Throw<UnauthorizedAccessException>(
                () => File.WriteAllText(Path.Combine(gameDir, "new.txt"), string.Empty),
                "precondition: the folder must refuse new files, or this proves nothing");

            // Act
            CliResult launch = await _fixture.RunCliAsync(
                $"launch \"{translationsPath}\" --skip-sync -d \"{datPath}\"", workingDirectory: workDir);
            await _fixture.RunCliAsync($"export -d \"{datPath}\" -o \"{exportPath}\"", workingDirectory: workDir);

            // Assert: only a patch whose save worked writes the snapshot.
            File.Exists(translationsPath + ".iterations").ShouldBeTrue($"stdout: {launch.Stdout}");
            ReadContents(exportPath, translationsPath).ShouldBe(ReadContents(translationsPath, translationsPath));
        }
        finally
        {
            _ = await E2ETestFixture.RunIcaclsAsync($"\"{gameDir}\" /remove:d *S-1-1-0");
            _fixture.DeleteTempDir(gameDir);
            _fixture.DeleteTempDir(workDir);
        }
    }

    public StoppedPatchE2ETests(E2ETestFixture fixture)
    {
        _fixture = fixture;
    }

    /// <summary>A copy with an empty backup next to it, so <c>patch</c> does not make a second copy of 2 GB.</summary>
    private string CreateDatCopy()
    {
        string datPath = _fixture.CreateTempDatCopy();
        File.WriteAllBytes(PatchedDat.BackupPathOf(datPath), []);

        return datPath;
    }

    /// <summary>
    /// The DAT's own export with <see cref="AddedText"/> at the end of every text, so the save is as big as a
    /// save can be and takes long enough to be killed.
    /// </summary>
    private string WriteTranslationOfEveryText(string directory)
    {
        string path = Path.Combine(directory, "every-text.txt");
        File.WriteAllLines(path, ReadRows(_fixture.CachedExportPath).Select(row =>
        {
            int textEnd = EndOfText(row);
            return $"{row[..textEnd]}{AddedText}{row[textEnd..]}";
        }));

        return path;
    }

    /// <summary>
    /// The moment the DAT gets a new length. The library lets the file grow right after it sets the mark and
    /// before it writes the changes, and it does not let another program read the mark itself.
    /// </summary>
    private static Func<bool> ChangesOf(string datPath)
    {
        long lengthBefore = new FileInfo(datPath).Length;

        return () => new FileInfo(datPath).Length != lengthBefore;
    }

    private static bool HasStoppedWrite(string datPath)
    {
        using FileStream stream = File.OpenRead(datPath);
        byte[] fileStart = new byte[DatFileHeader.StoppedWriteBytesNeeded];
        stream.ReadExactly(fileStart);

        return DatFileHeader.HasStoppedWrite(fileStart);
    }

    private static async Task<bool> HaveSameBytesAsync(string leftPath, string rightPath)
    {
        await using FileStream left = File.OpenRead(leftPath);
        await using FileStream right = File.OpenRead(rightPath);

        if (left.Length != right.Length)
        {
            return false;
        }

        byte[] leftBuffer = new byte[1 << 20];
        byte[] rightBuffer = new byte[1 << 20];
        int read;

        while ((read = await left.ReadAtLeastAsync(leftBuffer, leftBuffer.Length, throwOnEndOfStream: false)) > 0)
        {
            await right.ReadExactlyAsync(rightBuffer.AsMemory(0, read));

            if (!leftBuffer.AsSpan(0, read).SequenceEqual(rightBuffer.AsSpan(0, read)))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Compares the rows without their last column: the digest is of the text in the DAT, so it changes with
    /// the text.
    /// </summary>
    private static (int Missing, int Unexpected) CompareRows(string expectedPath, string actualPath)
    {
        HashSet<string> expected = [.. ReadRows(expectedPath).Select(WithoutDigest)];
        int unexpected = ReadRows(actualPath).Count(row => !expected.Remove(WithoutDigest(row)));

        return (expected.Count, unexpected);
    }

    /// <summary>The text of every row in <paramref name="path"/> that <paramref name="keysPath"/> has too, by its two ids.</summary>
    private static SortedDictionary<string, string> ReadContents(string path, string keysPath)
    {
        TranslationFileParser parser = new();
        HashSet<string> keys = [.. ReadRows(keysPath).Select(KeyOf)];

        return new SortedDictionary<string, string>(
            ReadRows(path)
                .Where(row => keys.Contains(KeyOf(row)))
                .ToDictionary(KeyOf, row => parser.ParseLine(row).Value.Content),
            StringComparer.Ordinal);
    }

    private static IEnumerable<string> ReadRows(string path) =>
        File.ReadLines(path).Where(line => !string.IsNullOrWhiteSpace(line) && !line.StartsWith('#'));

    private static string KeyOf(string row) =>
        row[..row.IndexOf("||", row.IndexOf("||", StringComparison.Ordinal) + 2, StringComparison.Ordinal)];

    private static string WithoutDigest(string row) => row[..row.LastIndexOf("||", StringComparison.Ordinal)];

    /// <summary>Four columns follow the text, and none of them can hold the separator.</summary>
    private static int EndOfText(string row) =>
        Enumerable.Range(0, 4).Aggregate(
            row.Length,
            (end, _) => row.LastIndexOf("||", end - 1, StringComparison.Ordinal));
}

using System.Diagnostics;
using LotroKoniecDev.Application.Parsers;
using LotroKoniecDev.Domain.Models;

namespace LotroKoniecDev.Tests.E2E;

[CollectionDefinition("E2E")]
public sealed class E2ETestCollection : ICollectionFixture<E2ETestFixture>;

public sealed class E2ETestFixture : IAsyncLifetime
{
    private const string DatFileName = "client_local_English.dat";
    private const string CliProjectName = "LotroKoniecDev.Cli";

    private readonly List<string> _tempDirectories = [];

    public string DatFilePath { get; private set; } = string.Empty;
    public string CliExePath { get; private set; } = string.Empty;
    /// <summary>
    /// The translation file every patch test uses: the repo's rows with each <c>source_digest</c>
    /// re-stamped from this DAT's own export (see <see cref="StampSourceDigests"/>).
    /// </summary>
    public string TranslationsPolishPath { get; private set; } = string.Empty;

    /// <summary>The committed <c>translations/polish.txt</c>, before the digests are re-stamped.</summary>
    public string RepoTranslationsPolishPath { get; private set; } = string.Empty;
    public bool IsDatFileAvailable { get; private set; }
    public string CachedExportPath { get; private set; } = string.Empty;
    public CliResult? CachedExportResult { get; private set; }

    public async Task InitializeAsync()
    {
        string testDataDir = FindTestDataDirectory();
        DatFilePath = Path.Combine(testDataDir, DatFileName);

        if (!File.Exists(DatFilePath))
        {
            IsDatFileAvailable = false;
            return;
        }
        await BuildCliProjectAsync();
        CliExePath = FindCliExe();
        RepoTranslationsPolishPath = FindTranslationsFile("polish.txt");
        IsDatFileAvailable = true;

        // Clean up orphaned temp dirs from previous crashed runs (older than 1h)
        foreach (string dir in Directory.GetDirectories(Path.GetTempPath(), "lotro_e2e_*"))
        {
            try
            {
                if (Directory.GetCreationTimeUtc(dir) < DateTime.UtcNow.AddHours(-1))
                {
                    DeleteWithReadOnlyFiles(dir);
                }
            }
            catch
            {
                // ignored
            }
        }

        // Pre-export once for all tests to share
        string exportDir = CreateTempDir();
        CachedExportPath = Path.Combine(exportDir, "export.txt");
        CachedExportResult = await RunCliAsync($"export -d \"{DatFilePath}\" -o \"{CachedExportPath}\"");

        if (CachedExportResult.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"Cached export failed with exit code {CachedExportResult.ExitCode}. " +
                $"stderr: {CachedExportResult.Stderr}");
        }

        TranslationsPolishPath = StampSourceDigests(RepoTranslationsPolishPath, CachedExportPath, exportDir);
    }

    /// <summary>
    /// Rewrites the repo's translation file so each row's <c>source_digest</c> comes from the export of
    /// this DAT (ADR-0047), as a translator's file would after <c>export</c>. Digests committed by hand
    /// would be wrong for anyone whose game is on another version, and the guard would skip every row.
    /// </summary>
    private static string StampSourceDigests(string translationsPath, string exportPath, string outputDir)
    {
        TranslationFileParser parser = new();
        Dictionary<string, string> digestsByKey = [];

        foreach (Translation exported in parser.ParseFile(exportPath).Value.Translations)
        {
            if (exported.SourceDigest is not null)
            {
                digestsByKey[$"{exported.FileId}||{exported.GossipId}"] = exported.SourceDigest;
            }
        }

        List<string> stamped = [];

        foreach (string line in File.ReadLines(translationsPath))
        {
            if (string.IsNullOrWhiteSpace(line) || line.TrimStart().StartsWith('#'))
            {
                stamped.Add(line);
                continue;
            }

            string[] fields = line.Split("||");
            if (fields.Length < 6)
            {
                stamped.Add(line);
                continue;
            }

            string withoutDigest = IsWireDigest(fields[^1])
                ? line[..line.LastIndexOf("||", StringComparison.Ordinal)]
                : line;

            stamped.Add(digestsByKey.TryGetValue($"{fields[0]}||{fields[1]}", out string? digest)
                ? $"{withoutDigest}||{digest}"
                : withoutDigest);
        }

        string stampedPath = Path.Combine(outputDir, "polish-digested.txt");
        File.WriteAllLines(stampedPath, stamped);

        return stampedPath;
    }

    private static bool IsWireDigest(string field)
        => field.Length == 16 && field.All(char.IsAsciiHexDigit);

    public Task DisposeAsync()
    {
        foreach (string dir in _tempDirectories.ToList())
        {
            DeleteTempDir(dir);
        }

        return Task.CompletedTask;
    }

    public async Task<CliResult> RunCliAsync(string args, int timeoutSeconds = 120, string? workingDirectory = null)
    {
        using Process process = StartCli(args, workingDirectory);

        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();

        using CancellationTokenSource cts = new(TimeSpan.FromSeconds(timeoutSeconds));

        try
        {
            await process.WaitForExitAsync(cts.Token);
        }
        catch (OperationCanceledException)
        {
            process.Kill(entireProcessTree: true);
            throw new TimeoutException(
                $"CLI process did not exit within {timeoutSeconds}s. Args: {args}");
        }

        string stdout = await stdoutTask;
        string stderr = await stderrTask;

        return new CliResult(process.ExitCode, stdout, stderr);
    }

    /// <summary>
    /// Runs the CLI and kills it at the moment the test names, as Task Manager would. A CLI that ends
    /// before that moment, or does not reach it in two minutes, is an error.
    /// </summary>
    /// <param name="isTimeToKill">Asked again and again while the CLI runs, so it must be quick.</param>
    public async Task RunCliAndKillAsync(string args, string workingDirectory, Func<bool> isTimeToKill)
    {
        using Process process = StartCli(args, workingDirectory);

        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();
        Stopwatch watch = Stopwatch.StartNew();
        bool isTime = false;

        try
        {
            while (!isTime && !process.HasExited && watch.Elapsed < TimeSpan.FromMinutes(2))
            {
                await Task.Delay(1);
                isTime = isTimeToKill();
            }
        }
        finally
        {
            process.Kill();
            await process.WaitForExitAsync();
        }

        string stdout = await stdoutTask;
        string stderr = await stderrTask;

        if (!isTime)
        {
            throw new InvalidOperationException(
                $"The CLI never reached the moment to kill it. Args: {args}\nstdout: {stdout}\nstderr: {stderr}");
        }
    }

    public string CreateTempDatCopy()
    {
        string tempDir = CreateTempDir();
        string destPath = Path.Combine(tempDir, DatFileName);

        try
        {
            File.Copy(DatFilePath, destPath);
        }
        catch
        {
            // A copy that failed halfway (a full disk) must not stay until the collection ends.
            DeleteTempDir(tempDir);
            throw;
        }

        return destPath;
    }

    public string CreateTempDir()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), $"lotro_e2e_{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempDir);
        _tempDirectories.Add(tempDir);
        return tempDir;
    }

    /// <summary>
    /// Deletes a temp folder now, best effort. A folder that cannot be deleted stays on the list, so
    /// the end of the collection tries again.
    /// </summary>
    public void DeleteTempDir(string tempDir)
    {
        try
        {
            if (Directory.Exists(tempDir))
            {
                DeleteWithReadOnlyFiles(tempDir);
            }

            _tempDirectories.Remove(tempDir);
        }
        catch
        {
            // Best-effort cleanup
        }
    }

    public static async Task<int> RunIcaclsAsync(string arguments)
    {
        using Process process = new();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = "icacls",
            Arguments = arguments,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        process.Start();

        // Read both pipes at once: reading one to its end first can block when the other fills up.
        await Task.WhenAll(process.StandardError.ReadToEndAsync(), process.StandardOutput.ReadToEndAsync());
        await process.WaitForExitAsync();

        return process.ExitCode;
    }

    /// <summary>
    /// <see cref="Directory.Delete(string, bool)"/> refuses a read-only file on Windows, and a test may
    /// have left one, so the flag goes first.
    /// </summary>
    private static void DeleteWithReadOnlyFiles(string dir)
    {
        foreach (string file in Directory.GetFiles(dir, "*", SearchOption.AllDirectories))
        {
            FileAttributes attributes = File.GetAttributes(file);
            if (attributes.HasFlag(FileAttributes.ReadOnly))
            {
                File.SetAttributes(file, attributes & ~FileAttributes.ReadOnly);
            }
        }

        Directory.Delete(dir, recursive: true);
    }

    /// <summary>Starts the CLI with an empty input, so a prompt gets end of input instead of hanging.</summary>
    private Process StartCli(string args, string? workingDirectory)
    {
        ProcessStartInfo startInfo = new()
        {
            FileName = CliExePath,
            Arguments = args,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            RedirectStandardInput = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        if (workingDirectory is not null)
        {
            startInfo.WorkingDirectory = workingDirectory;
        }

        // The x64 test runner sets DOTNET_ROOT to the x64 path. The x86 CLI exe
        // inherits this and tries to load x64 hostfxr.dll, which fails.
        // Clearing it lets the x86 apphost find its runtime via registry probing.
        startInfo.Environment.Remove("DOTNET_ROOT");

        Process process = new() { StartInfo = startInfo };
        process.Start();
        process.StandardInput.Close();

        return process;
    }

    private static async Task BuildCliProjectAsync()
    {
        string solutionRoot = FindSolutionRoot();
        string cliProjectPath = Path.Combine(solutionRoot, "src", "Patcher", CliProjectName);

        using Process process = new();
        process.StartInfo = new ProcessStartInfo
        {
            FileName = "dotnet",
            Arguments = $"build \"{cliProjectPath}\" --no-restore -v q",
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };

        process.Start();

        Task<string> stdoutTask = process.StandardOutput.ReadToEndAsync();
        Task<string> stderrTask = process.StandardError.ReadToEndAsync();

        await process.WaitForExitAsync();

        if (process.ExitCode != 0)
        {
            string stdout = await stdoutTask;
            string stderr = await stderrTask;
            throw new InvalidOperationException(
                $"CLI build failed (exit code {process.ExitCode}).\nstdout: {stdout}\nstderr: {stderr}");
        }
    }

    private static string FindTestDataDirectory()
    {
        string assemblyDir = AppContext.BaseDirectory;
        DirectoryInfo? dir = new(assemblyDir);

        while (dir is not null)
        {
            string testDataPath = Path.Combine(dir.FullName, "TestData");
            if (Directory.Exists(testDataPath)
                && File.Exists(Path.Combine(dir.FullName, "LotroKoniecDev.Tests.E2E.csproj")))
            {
                return testDataPath;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException(
            "Could not find TestData directory. Ensure you are running from the E2E test project.");
    }

    private static string FindCliExe()
    {
        string solutionRoot = FindSolutionRoot();
        string cliBinDir = Path.Combine(solutionRoot, "src", "Patcher", CliProjectName, "bin");

        if (!Directory.Exists(cliBinDir))
        {
            throw new InvalidOperationException(
                $"CLI bin directory not found at {cliBinDir}. Build the CLI first: dotnet build src/Patcher/{CliProjectName}");
        }

        string exeName = $"{CliProjectName}.exe";
        string exePath = Directory.GetFiles(cliBinDir, exeName, SearchOption.AllDirectories)
            .OrderByDescending(File.GetLastWriteTimeUtc)
            .FirstOrDefault()
            ?? throw new InvalidOperationException(
                $"CLI exe '{exeName}' not found under {cliBinDir}. Build the CLI first: dotnet build src/Patcher/{CliProjectName}");

        return exePath;
    }

    private static string FindTranslationsFile(string fileName)
    {
        string solutionRoot = FindSolutionRoot();
        string path = Path.Combine(solutionRoot, "translations", fileName);

        if (!File.Exists(path))
        {
            throw new InvalidOperationException(
                $"Translations file not found at {path}.");
        }

        return path;
    }

    private static string FindSolutionRoot()
    {
        string assemblyDir = AppContext.BaseDirectory;
        DirectoryInfo? dir = new(assemblyDir);

        while (dir is not null)
        {
            if (dir.GetFiles("*.slnx").Length > 0 || dir.GetFiles("*.sln").Length > 0)
            {
                return dir.FullName;
            }

            dir = dir.Parent;
        }

        throw new InvalidOperationException(
            "Could not find solution root. Ensure the .slnx file exists.");
    }
}

public sealed record CliResult(int ExitCode, string Stdout, string Stderr);

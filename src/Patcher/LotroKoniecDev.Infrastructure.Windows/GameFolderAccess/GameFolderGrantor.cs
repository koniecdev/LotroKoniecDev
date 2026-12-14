using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;
using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Features.GameFolderAccess;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Infrastructure.Windows.GameLaunching;
using Microsoft.Win32.SafeHandles;

namespace LotroKoniecDev.Infrastructure.Windows.GameFolderAccess;

/// <summary>
/// Gives write rights with <c>icacls.exe</c> from the Windows system folder, so no code of ours ever runs
/// with admin rights (#1707). The path comes from the open file's handle, not from the settings, so a link
/// in the saved path cannot point the grant at another folder.
/// </summary>
public sealed partial class GameFolderGrantor : IGameFolderGrantor
{
    /// <summary>The built-in Users group by its SID, because its name differs between Windows languages.</summary>
    private const string UsersGroup = "*S-1-5-32-545";

    private const string TrustedInstallerSid = "S-1-5-80-956008885-3418522649-1831038044-1853292631-2271478464";

    private const string LongPathPrefix = @"\\?\";

    private const string LongNetworkPathPrefix = @"\\?\UNC\";

    private static readonly SecurityIdentifier[] AdministratorOwners =
    [
        new(WellKnownSidType.BuiltinAdministratorsSid, null),
        new(WellKnownSidType.LocalSystemSid, null),
        new(TrustedInstallerSid)
    ];

    private readonly Func<ProcessStartInfo, Process?> _startProcess;
    private readonly Func<string, SecurityIdentifier?> _readOwner;

    /// <remarks>
    /// The system folder comes from Windows, never from <c>%SystemRoot%</c> or <c>PATH</c>, which any program
    /// of the player can set. A folder grant is inherited, so a game file the launcher makes again has it too.
    /// </remarks>
    internal static ProcessStartInfo CreateStartInfo(GameFolderFacts facts, GameFolderGrantScope scope)
    {
        string systemFolder = Environment.GetFolderPath(Environment.SpecialFolder.System);
        return new ProcessStartInfo
        {
            FileName = Path.Combine(systemFolder, "icacls.exe"),
            Arguments = scope is GameFolderGrantScope.WholeFolder
                ? $"\"{facts.Folder}\" /grant {UsersGroup}:(OI)(CI)M"
                : $"\"{facts.GameFilePath}\" /grant {UsersGroup}:M",
            WorkingDirectory = systemFolder,
            Verb = "runas",
            // A verb works only through the shell.
            UseShellExecute = true,
            WindowStyle = ProcessWindowStyle.Hidden
        };
    }

    public Result<IHeldGameFile> Hold(string datFilePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(datFilePath);

        string fullPath = Path.GetFullPath(datFilePath);
        FileStream? stream = null;
        try
        {
            // Not shared for delete: that is what stops a rename of the file and of every folder above it.
            stream = new FileStream(fullPath, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            string realPath = RealPathOf(stream.SafeFileHandle);
            string folder = Path.GetDirectoryName(realPath) ?? realPath;
            GameFolderFacts facts = new(
                realPath,
                Environment.GetFolderPath(Environment.SpecialFolder.Windows),
                File.Exists(Path.Combine(folder, GameLauncher.LauncherExecutable)));

            HeldGameFile held = new(stream, facts, _startProcess, _readOwner);
            stream = null;
            return Result.Success<IHeldGameFile>(held);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or Win32Exception)
        {
            return Result.Failure<IHeldGameFile>(DomainErrors.GameFolderAccess.GameFileUnreadable(fullPath, ex.Message));
        }
        finally
        {
            stream?.Dispose();
        }
    }

    public GameFolderGrantor()
        : this(Process.Start, ReadOwner)
    {
    }

    /// <summary>
    /// Tests replace the start, so each answer Windows can give is tested with no prompt, and the owner read,
    /// because only an administrator could give a test folder Administrators as its owner.
    /// </summary>
    internal GameFolderGrantor(Func<ProcessStartInfo, Process?> startProcess, Func<string, SecurityIdentifier?>? readOwner = null)
    {
        _startProcess = startProcess;
        _readOwner = readOwner ?? ReadOwner;
    }

    /// <summary>The path Windows itself knows the file by. The prefix goes, because the player reads the path.</summary>
    private static string RealPathOf(SafeFileHandle file)
    {
        char[] buffer = new char[short.MaxValue];
        uint length = GetFinalPathNameByHandleW(file, buffer, (uint)buffer.Length, 0);
        if (length == 0 || length >= buffer.Length)
        {
            throw new Win32Exception(Marshal.GetLastPInvokeError());
        }

        string path = new(buffer, 0, (int)length);
        return path switch
        {
            _ when path.StartsWith(LongNetworkPathPrefix, StringComparison.Ordinal) => $@"\\{path[LongNetworkPathPrefix.Length..]}",
            _ when path.StartsWith(LongPathPrefix, StringComparison.Ordinal) => path[LongPathPrefix.Length..],
            _ => path
        };
    }

    /// <summary>
    /// Walked by hand, because .NET's own walk follows a junction, and one that points up would never end. A link
    /// is listed but not entered. A folder that cannot be listed fails the hold, so nothing unseen gets the grant.
    /// </summary>
    private static List<DirectoryInfo> SubfoldersOf(string folder)
    {
        EnumerationOptions options = new() { AttributesToSkip = 0, IgnoreInaccessible = false };
        List<DirectoryInfo> found = [];
        Queue<DirectoryInfo> toList = new([new DirectoryInfo(folder)]);
        while (toList.TryDequeue(out DirectoryInfo? current))
        {
            foreach (DirectoryInfo child in current.EnumerateDirectories("*", options))
            {
                found.Add(child);
                if (!child.Attributes.HasFlag(FileAttributes.ReparsePoint))
                {
                    toList.Enqueue(child);
                }
            }
        }

        return found;
    }

    private static SecurityIdentifier? ReadOwner(string folder) =>
        new DirectoryInfo(folder).GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier))
            as SecurityIdentifier;

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint GetFinalPathNameByHandleW(
        SafeFileHandle file, [Out] char[] path, uint pathLength, uint flags);

    private sealed class HeldGameFile : IHeldGameFile
    {
        /// <summary>Win32 <c>ERROR_CANCELLED</c>: the player said no to the admin prompt.</summary>
        private const int ErrorCancelled = 1223;

        private readonly FileStream _stream;
        private readonly Func<ProcessStartInfo, Process?> _startProcess;
        private readonly Func<string, SecurityIdentifier?> _readOwner;

        public GameFolderFacts Facts { get; }

        public Result<GameFolderTree> ReadTree()
        {
            try
            {
                List<string> subfolders = [];
                bool holdsALink = false;
                foreach (DirectoryInfo subfolder in SubfoldersOf(Facts.Folder))
                {
                    subfolders.Add(subfolder.FullName);
                    holdsALink |= subfolder.Attributes.HasFlag(FileAttributes.ReparsePoint);
                }

                return Result.Success(new GameFolderTree(
                    subfolders.Prepend(Facts.Folder).All(IsOwnedByAdministrators), holdsALink, subfolders));
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException)
            {
                return Result.Failure<GameFolderTree>(DomainErrors.GameFolderAccess.TreeUnreadable(Facts.Folder, ex.Message));
            }
        }

        public async Task<Result<int>> GrantAsync(GameFolderGrantScope scope, CancellationToken cancellationToken)
        {
            try
            {
                using Process? tool = _startProcess(CreateStartInfo(Facts, scope));
                if (tool is null)
                {
                    return Result.Failure<int>(DomainErrors.GameFolderAccess.ToolNotStarted("Windows started no process."));
                }

                await tool.WaitForExitAsync(cancellationToken);
                return Result.Success(tool.ExitCode);
            }
            catch (Win32Exception ex) when (ex.NativeErrorCode == ErrorCancelled)
            {
                return Result.Failure<int>(DomainErrors.GameFolderAccess.PromptDeclined);
            }
            catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException)
            {
                return Result.Failure<int>(DomainErrors.GameFolderAccess.ToolNotStarted(ex.Message));
            }
        }

        public void Dispose() => _stream.Dispose();

        public HeldGameFile(
            FileStream stream,
            GameFolderFacts facts,
            Func<ProcessStartInfo, Process?> startProcess,
            Func<string, SecurityIdentifier?> readOwner)
        {
            _stream = stream;
            Facts = facts;
            _startProcess = startProcess;
            _readOwner = readOwner;
        }

        private bool IsOwnedByAdministrators(string folder) =>
            _readOwner(folder) is { } owner && AdministratorOwners.Contains(owner);
    }
}

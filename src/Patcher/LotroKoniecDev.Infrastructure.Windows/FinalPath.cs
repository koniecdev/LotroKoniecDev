using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace LotroKoniecDev.Infrastructure.Windows;

/// <summary>The path Windows itself knows an open file by, with every link and short name resolved.</summary>
internal static partial class FinalPath
{
    private const string LongPathPrefix = @"\\?\";

    private const string LongNetworkPathPrefix = @"\\?\UNC\";

    /// <summary>
    /// For a file opened by path, Windows gives the name it was opened by, so a hard link keeps its own name.
    /// The prefix goes, because the player reads the path.
    /// </summary>
    /// <exception cref="Win32Exception">Windows could not give the path.</exception>
    internal static string Of(SafeFileHandle file)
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

    [LibraryImport("kernel32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    private static partial uint GetFinalPathNameByHandleW(
        SafeFileHandle file, [Out] char[] path, uint pathLength, uint flags);
}

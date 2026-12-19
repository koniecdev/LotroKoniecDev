using System.Runtime.InteropServices;

namespace LotroKoniecDev.Tests.Infrastructure.Shared;

/// <summary>
/// The 8.3 short name Windows keeps for a folder, as a hostile list could write it. On a volume that makes no
/// short names, Windows hands the long name back, and a test still checks the same refusal.
/// </summary>
internal static partial class ShortPathName
{
    private const int BufferLength = 1024;

    public static unsafe string For(string path)
    {
        char* buffer = stackalloc char[BufferLength];
        uint length = GetShortPathNameW(path, buffer, BufferLength);
        return length is > 0 and < BufferLength ? new string(buffer, 0, (int)length) : path;
    }

    [LibraryImport("kernel32.dll", StringMarshalling = StringMarshalling.Utf16)]
    private static unsafe partial uint GetShortPathNameW(string longPath, char* shortPath, uint length);
}

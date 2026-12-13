using System.Runtime.InteropServices;
using System.Security.Principal;

namespace LotroKoniecDev.DesktopApp;

/// <summary>
/// Whether this start has admin rights that the app does not need (#1707). The app would pass them on to the
/// game's launcher and to everything else it starts, so such a start ends with a message.
/// </summary>
internal static partial class AdminRightsCheck
{
    /// <summary>Win32 <c>TokenElevationType</c> of <c>GetTokenInformation</c>.</summary>
    private const int TokenElevationTypeClass = 18;

    /// <summary>
    /// Only <see cref="ElevationType.Full"/> means that the same player also has a start without admin rights.
    /// With UAC off, and for the built-in Administrator account, there is none: refusing would lock them out.
    /// </summary>
    public static bool MustRefuse(ElevationType? elevationType) => elevationType is ElevationType.Full;

    /// <returns><c>null</c> when Windows does not say, which never stops the start.</returns>
    public static ElevationType? Read()
    {
        using WindowsIdentity identity = WindowsIdentity.GetCurrent(TokenAccessLevels.Query);
        return GetTokenInformation(
            identity.AccessToken.DangerousGetHandle(), TokenElevationTypeClass, out int value, sizeof(int), out _)
            ? (ElevationType)value
            : null;
    }

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetTokenInformation(
        IntPtr token, int informationClass, out int information, int informationLength, out int returnLength);
}

namespace LotroKoniecDev.DesktopApp;

/// <summary>Win32 <c>TOKEN_ELEVATION_TYPE</c>.</summary>
internal enum ElevationType
{
    /// <summary>The account has only one token: a standard user, UAC turned off, or the built-in Administrator.</summary>
    Default = 1,

    /// <summary>An administrator's start with admin rights.</summary>
    Full = 2,

    /// <summary>An administrator's normal start.</summary>
    Limited = 3
}

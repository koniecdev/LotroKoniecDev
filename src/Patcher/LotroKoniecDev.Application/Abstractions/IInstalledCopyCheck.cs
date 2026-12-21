namespace LotroKoniecDev.Application.Abstractions;

/// <summary>
/// Tells whether the running program is the installed app. The installer always updates the installed app
/// and starts it, so a copy in another folder that ran it would find the same update at every start (#1712).
/// </summary>
public interface IInstalledCopyCheck
{
    RunningCopy Check();
}

public enum RunningCopy
{
    /// <summary>The running program is the one in the folder the installer updates.</summary>
    ThisCopy,

    /// <summary>
    /// No install is on record, or its folder holds no program. The installer would then make a new install,
    /// so the update goes on (owner decision of 2026-12-21 on #1712).
    /// </summary>
    NoInstalledApp,

    /// <summary>A path could not be read or resolved. The update goes on, so a real install never stops updating.</summary>
    Unknown,

    /// <summary>The install on record holds another program: an update would reach that one, not this copy.</summary>
    AnotherCopy
}

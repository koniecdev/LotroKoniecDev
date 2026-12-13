using System.Net;
using System.Net.Sockets;

namespace LotroKoniecDev.Application.Features.ErrorReporting;

/// <summary>The names of this computer and its player, which a report must not hold.</summary>
/// <param name="HostName">The DNS name. <see cref="Environment.MachineName"/> cuts a name to 15 characters.</param>
public sealed record ComputerNames(string AccountName, string ProfilePath, string MachineName, string HostName)
{
    public static ComputerNames Current() => Current(Dns.GetHostName);

    /// <summary>For tests: Windows with a broken network stack refuses the DNS name.</summary>
    internal static ComputerNames Current(Func<string> readHostName) =>
        new(
            Environment.UserName,
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.MachineName,
            HostNameOrNothing(readHostName));

    /// <summary>The app builds its windows with these names, so a refused one must not stop it from opening.</summary>
    private static string HostNameOrNothing(Func<string> readHostName)
    {
        try
        {
            return readHostName();
        }
        catch (SocketException)
        {
            return string.Empty;
        }
    }
}

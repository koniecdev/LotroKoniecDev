using System.Net;
using System.Net.Sockets;

namespace LotroKoniecDev.Application.Features.ErrorReporting;

/// <summary>The names of this computer and its player, which a report must not hold.</summary>
/// <param name="HostName">The DNS name. <see cref="Environment.MachineName"/> cuts a name to 15 characters.</param>
public sealed record ComputerNames(string AccountName, string ProfilePath, string MachineName, string HostName)
{
    public static ComputerNames Current() =>
        new(
            Environment.UserName,
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
            Environment.MachineName,
            ReadHostName());

    private static string ReadHostName()
    {
        try
        {
            return Dns.GetHostName();
        }
        catch (SocketException)
        {
            return string.Empty;
        }
    }
}

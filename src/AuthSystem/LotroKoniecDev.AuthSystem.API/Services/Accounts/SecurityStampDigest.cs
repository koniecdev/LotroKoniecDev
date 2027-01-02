using System.Buffers.Text;
using System.Security.Cryptography;
using System.Text;

namespace LotroKoniecDev.AuthSystem.API.Services.Accounts;

/// <summary>
/// A hash of an account's security stamp that is safe to store in a message. It can show that the stamp
/// has changed, and it never gives the stamp away (ADR-0038 §2, #1799).
/// </summary>
internal static class SecurityStampDigest
{
    public static string Of(string securityStamp) =>
        Base64Url.EncodeToString(SHA256.HashData(Encoding.UTF8.GetBytes(securityStamp)));
}

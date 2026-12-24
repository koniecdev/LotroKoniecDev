using Microsoft.AspNetCore.Authentication;

namespace LotroKoniecDev.Frontend.Infrastructure.Auth.SilentSignIn;

/// <summary>
/// Marks a sign-in the visitor did not ask for. It travels in the encrypted <c>state</c>, so when the
/// return fails, the website knows to show the wanted page and no error.
/// </summary>
internal static class SilentSignInMark
{
    private const string ItemName = ".silent";

    internal static void AddTo(AuthenticationProperties properties) =>
        properties.Items[ItemName] = bool.TrueString;

    internal static bool IsOn(AuthenticationProperties? properties) =>
        properties is not null && properties.Items.ContainsKey(ItemName);
}

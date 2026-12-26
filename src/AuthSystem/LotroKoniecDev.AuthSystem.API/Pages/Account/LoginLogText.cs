namespace LotroKoniecDev.AuthSystem.API.Pages.Account;

/// <summary>
/// The Grafana rule <c>lotro-unconfirmed-sign-in</c> matches this prefix (#1510). The rule changes at the
/// merge and watches prod too, so it must match the old text until prod runs the new one (runbook,
/// Observability).
/// </summary>
internal static class LoginLogText
{
    public const string EmailNotConfirmedPrefix = "Failed login: email not confirmed.";

    public const string EmailNotConfirmedTemplate = EmailNotConfirmedPrefix + " UserId: {UserId}, IP: {IP}";
}

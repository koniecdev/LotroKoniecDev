using LotroKoniecDev.AuthSystem.Contracts.Features.SecurityEvents;

namespace LotroKoniecDev.Frontend.Components.Pages.SecurityEvents;

/// <summary>
/// Polish labels for the names the trail sends. A name added on the server before this list shows as it
/// is, so the row still says something.
/// </summary>
internal static class SecurityEventDisplay
{
    public static string Kind(string kind) => kind switch
    {
        SecurityEventNames.Kinds.AccountCreated => "Założenie konta",
        SecurityEventNames.Kinds.EmailConfirmed => "Potwierdzenie adresu e-mail",
        SecurityEventNames.Kinds.SignInSucceeded => "Logowanie",
        SecurityEventNames.Kinds.SignInRefused => "Odrzucone logowanie",
        SecurityEventNames.Kinds.LockoutStarted => "Blokada konta po błędnych hasłach",
        SecurityEventNames.Kinds.PasswordChanged => "Zmiana hasła",
        SecurityEventNames.Kinds.PasswordResetRequested => "Prośba o reset hasła",
        SecurityEventNames.Kinds.PasswordResetCompleted => "Reset hasła",
        SecurityEventNames.Kinds.EmailChangeRequested => "Prośba o zmianę adresu e-mail",
        SecurityEventNames.Kinds.EmailChangeConfirmed => "Zmiana adresu e-mail",
        SecurityEventNames.Kinds.EmailChangeReverted => "Cofnięcie zmiany adresu e-mail",
        SecurityEventNames.Kinds.DeletionScheduled => "Zaplanowanie usunięcia konta",
        SecurityEventNames.Kinds.DeletionCancelled => "Anulowanie usunięcia konta",
        SecurityEventNames.Kinds.DeletionFinalized => "Usunięcie konta",
        SecurityEventNames.Kinds.DataExportDownloaded => "Pobranie danych konta",
        SecurityEventNames.Kinds.DataExportRefused => "Odmowa pobrania danych konta",
        _ => kind
    };

    public static string Actor(string actor) => actor switch
    {
        SecurityEventNames.Actors.Visitor => "Odwiedzający",
        SecurityEventNames.Actors.SignedInUser => "Zalogowany użytkownik",
        SecurityEventNames.Actors.PasswordHolder => "Osoba znająca hasło",
        SecurityEventNames.Actors.MailLinkHolder => "Osoba z linkiem z e-maila",
        SecurityEventNames.Actors.System => "System (zadanie w tle)",
        _ => actor
    };

    public static string? Reason(string? reason) => reason switch
    {
        null => null,
        SecurityEventNames.Reasons.WrongPassword => "błędne hasło",
        SecurityEventNames.Reasons.NoPassword => "brak hasła",
        SecurityEventNames.Reasons.DeletionScheduled => "konto czeka na usunięcie",
        _ => reason
    };

    /// <summary>
    /// Rows a guessing attack writes by the hundred, so the colour lets them recede.
    /// </summary>
    public static string BadgeClass(string kind) => kind switch
    {
        SecurityEventNames.Kinds.SignInRefused or SecurityEventNames.Kinds.LockoutStarted
            or SecurityEventNames.Kinds.DataExportRefused => "badge-warning",
        SecurityEventNames.Kinds.EmailChangeConfirmed or SecurityEventNames.Kinds.EmailChangeReverted
            or SecurityEventNames.Kinds.DeletionScheduled or SecurityEventNames.Kinds.DeletionFinalized
            or SecurityEventNames.Kinds.PasswordChanged or SecurityEventNames.Kinds.PasswordResetCompleted => "badge-danger",
        _ => "badge-neutral"
    };
}

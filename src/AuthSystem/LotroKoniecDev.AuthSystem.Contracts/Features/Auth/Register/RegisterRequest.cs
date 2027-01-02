namespace LotroKoniecDev.AuthSystem.Contracts.Features.Auth.Register;

public sealed record RegisterRequest(
    string Email,
    bool AcceptedPrivacyPolicy,
    bool AcceptedTermsOfService);

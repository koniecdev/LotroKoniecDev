namespace LotroKoniecDev.TranslationSystem.API.Auth;

internal static class AuthorizationPolicies
{
    public const string RequireAuthenticatedUser = nameof(RequireAuthenticatedUser);
    public const string RequireAdminRole = nameof(RequireAdminRole);
    public const string RequireTranslatorRole = nameof(RequireTranslatorRole);

    /// <summary>Reviewers and the admin, who can do all a reviewer can (spec 0014).</summary>
    public const string RequireReviewerRole = nameof(RequireReviewerRole);

    public const string ApiScope = nameof(ApiScope);
    public const string RequireServiceScope = nameof(RequireServiceScope);
}

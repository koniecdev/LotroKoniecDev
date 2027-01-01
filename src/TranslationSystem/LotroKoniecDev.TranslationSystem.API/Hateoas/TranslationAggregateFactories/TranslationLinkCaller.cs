using System.Security.Claims;
using LotroKoniecDev.SharedKernel.Authorization;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.TranslationSystem.API.Auth.Provisioning;
using LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslatorAggregate;

namespace LotroKoniecDev.TranslationSystem.API.Hateoas.TranslationAggregateFactories;

/// <summary>
/// Who asks for the links of a translation. <see cref="TranslatorId"/> is for the state rule "never the author of
/// the text" (spec 0014). It is null for a caller who has no such link anyway, and for one with no profile.
/// </summary>
internal sealed record TranslationLinkCaller(bool IsAdmin, TranslatorId? TranslatorId)
{
    public static async ValueTask<TranslationLinkCaller> FromAsync(
        ClaimsPrincipal user,
        ITranslatorProvisioner translatorProvisioner,
        CancellationToken cancellationToken)
    {
        if (!user.IsInRole(AuthConstants.Roles.Admin))
        {
            return new TranslationLinkCaller(IsAdmin: false, TranslatorId: null);
        }

        // The middleware provisioned this caller at the start of the request, so this answer comes from memory.
        Result<TranslatorId> translatorId = await translatorProvisioner.ProvisionCurrentAsync(cancellationToken);

        return new TranslationLinkCaller(IsAdmin: true, translatorId.IsSuccess ? translatorId.Value : null);
    }
}

using System.Security.Claims;
using LotroKoniecDev.SharedKernel.Authorization;
using LotroKoniecDev.TranslationSystem.Contracts.Import;
using Microsoft.AspNetCore.Components.Endpoints;
using Microsoft.AspNetCore.Http.Features;

namespace LotroKoniecDev.Frontend.Components.Pages.ImportExport;

/// <summary>
/// Lets an admin send the game export (spec 0003), about 80 MB, and the catalog zip (spec 0008), about
/// 110 MB when it holds the whole Companion data. Every other form gets
/// <see cref="Infrastructure.Forms.FormBodyLimits"/>. This is no permission check: the page follows the API's
/// links, and the API decides who may import. A new role that may import has to join here. A role change
/// ends the session at the next token renewal (#1488), so an old role lives a few minutes at most.
/// </summary>
internal sealed class ImportUploadSizeMiddleware
{
    private readonly RequestDelegate _next;

    public Task InvokeAsync(HttpContext context)
    {
        if (context.GetEndpoint()?.Metadata.GetMetadata<ComponentTypeMetadata>()?.Type == typeof(ImportExport)
            && MaySendAnImport(context.User)
            && context.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } bodySize)
        {
            bodySize.MaxRequestBodySize = ImportUploadLimits.MaxUploadBytes;
        }

        return _next(context);
    }

    public ImportUploadSizeMiddleware(RequestDelegate next)
    {
        _next = next;
    }

    /// <summary>
    /// A request with no user may be an admin whose session ended while the page was open. The authorization
    /// sends them to the sign-in and nothing reads the form. But when the body is over the limit, the server
    /// also closes the connection, and the proxy shows a 502 instead of the redirect.
    /// </summary>
    private static bool MaySendAnImport(ClaimsPrincipal user) =>
        user.Identity is not { IsAuthenticated: true } || user.IsInRole(AuthConstants.Roles.Admin);
}

using Microsoft.AspNetCore.Http;

namespace LotroKoniecDev.Hateoas.ExceptionHandlers;

/// <summary>
/// One answer for every body over a limit. Several parts refuse such a body: minimal-API binding sets only the
/// status, with no exception handler, and a form that is too long ends as a plain bad request.
/// </summary>
public static class PayloadTooLargeProblemDetails
{
    public static void Complete(ProblemDetailsContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        if (context.HttpContext.Response.StatusCode != StatusCodes.Status413PayloadTooLarge)
        {
            return;
        }

        context.ProblemDetails.Title = "Payload Too Large";
        context.ProblemDetails.Type = "https://developer.mozilla.org/en-US/docs/Web/HTTP/Status/413";
        context.ProblemDetails.Extensions["errorCode"] = "Http.PayloadTooLarge";
    }
}

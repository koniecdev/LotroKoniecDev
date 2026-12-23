using Microsoft.Net.Http.Headers;

namespace LotroKoniecDev.Frontend.Infrastructure.Security;

/// <summary>
/// Keeps every temporary redirect of this site out of the browser's cache. On Back and in a restored tab,
/// Chromium and Firefox follow a stored redirect without asking the server, so one sign-in came back twice
/// and could loop (#1578). A permanent redirect means "remember this", so it stays out of the rule.
/// </summary>
internal sealed class RedirectNoStoreMiddleware
{
    private readonly RequestDelegate _next;

    public async Task InvokeAsync(HttpContext context)
    {
        // Decided when the response starts, because the sign-in handlers set their own header late.
        context.Response.OnStarting(() =>
        {
            HttpResponse response = context.Response;
            if (response.StatusCode is StatusCodes.Status302Found
                    or StatusCodes.Status303SeeOther
                    or StatusCodes.Status307TemporaryRedirect
                && !response.Headers.ContainsKey(HeaderNames.CacheControl))
            {
                response.Headers[HeaderNames.CacheControl] = "no-store";
            }

            return Task.CompletedTask;
        });

        await _next(context);
    }

    public RedirectNoStoreMiddleware(RequestDelegate next)
    {
        _next = next;
    }
}

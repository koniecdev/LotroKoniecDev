using LotroKoniecDev.Frontend.Infrastructure.Security;
using LotroKoniecDev.Frontend.Tests.Unit.Shared;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.Security;

public sealed class RedirectNoStoreMiddlewareTests
{
    [Theory]
    [InlineData(StatusCodes.Status302Found)]
    [InlineData(StatusCodes.Status303SeeOther)]
    [InlineData(StatusCodes.Status307TemporaryRedirect)]
    public async Task InvokeAsync_TemporaryRedirect_IsNotStored(int statusCode)
    {
        IHeaderDictionary headers = await SendAsync(context => context.Response.StatusCode = statusCode);

        headers.CacheControl.ToString().ShouldBe("no-store");
    }

    [Theory]
    [InlineData(StatusCodes.Status200OK)]
    [InlineData(StatusCodes.Status301MovedPermanently)]
    [InlineData(StatusCodes.Status304NotModified)]
    [InlineData(StatusCodes.Status308PermanentRedirect)]
    [InlineData(StatusCodes.Status404NotFound)]
    public async Task InvokeAsync_AnyOtherAnswer_KeepsItsHeaders(int statusCode)
    {
        IHeaderDictionary headers = await SendAsync(context => context.Response.StatusCode = statusCode);

        headers.ShouldBeEmpty();
    }

    [Fact]
    public async Task InvokeAsync_RedirectWithItsOwnCacheControl_KeepsIt()
    {
        IHeaderDictionary headers = await SendAsync(context =>
        {
            context.Response.StatusCode = StatusCodes.Status302Found;
            context.Response.Headers.CacheControl = "no-cache,no-store";
        });

        headers.CacheControl.ToString().ShouldBe("no-cache,no-store");
    }

    private static async Task<IHeaderDictionary> SendAsync(Action<HttpContext> answer)
    {
        RecordingResponseFeature responseFeature = new();
        FeatureCollection features = new();
        features.Set<IHttpRequestFeature>(new HttpRequestFeature());
        features.Set<IHttpResponseFeature>(responseFeature);
        RedirectNoStoreMiddleware middleware = new(context =>
        {
            answer(context);
            return Task.CompletedTask;
        });

        await middleware.InvokeAsync(new DefaultHttpContext(features));
        await responseFeature.FireOnStartingAsync();

        return responseFeature.Headers;
    }
}

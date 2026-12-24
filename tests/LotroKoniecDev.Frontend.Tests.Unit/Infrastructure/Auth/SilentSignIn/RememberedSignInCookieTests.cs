using LotroKoniecDev.Frontend.Infrastructure.Auth.SilentSignIn;
using Microsoft.AspNetCore.Http;

namespace LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.Auth.SilentSignIn;

public sealed class RememberedSignInCookieTests
{
    /// <summary>The local dev profile serves plain HTTP, and a browser drops a secure cookie there.</summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Write_OnEitherScheme_MarksTheCookieSecureOnlyOverHttps(bool isHttps)
    {
        DefaultHttpContext httpContext = new();
        httpContext.Request.IsHttps = isHttps;

        RememberedSignInCookie.Write(httpContext);

        httpContext.Response.Headers.SetCookie.ToString()
            .Contains("secure", StringComparison.OrdinalIgnoreCase)
            .ShouldBe(isHttps);
    }

    [Fact]
    public void Delete_WhenTheBrowserSentNoCookie_WritesNothing()
    {
        DefaultHttpContext httpContext = new();

        RememberedSignInCookie.Delete(httpContext);

        httpContext.Response.Headers.SetCookie.ShouldBeEmpty();
    }
}

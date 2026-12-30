using System.Net;
using LotroKoniecDev.Frontend.Tests.Integration.Shared;
using Microsoft.AspNetCore.WebUtilities;

namespace LotroKoniecDev.Frontend.Tests.Integration.Tests.Catalog;

/// <summary>
/// The catalog is only for signed-in people (#1955), and a link somebody sent must still open the same list
/// after the sign-in.
/// </summary>
public sealed class CatalogVisitorTests : IClassFixture<ProductionFrontendFactory>
{
    private readonly ProductionFrontendFactory _factory;

    [Theory]
    [InlineData("/catalog")]
    [InlineData("/catalog/Quest/1879048439")]
    [InlineData("/catalog?kind=Deed&category=Bree-land&search=%C5%82%C4%85ka%20%26%20las&progress=InProgress&sort=name%3Adesc&page=2&pageSize=25")]
    public async Task Get_AsAVisitor_GoesToTheSignInWithTheWholeAddress(string address)
    {
        // Arrange
        using CookieJarBrowser browser = new(_factory);

        // Act
        using HttpResponseMessage response = await browser.GetAsync(address);

        // Assert
        response.StatusCode.ShouldBe(HttpStatusCode.Redirect);
        Uri redirectedTo = new(new Uri("https://localhost"), response.Headers.Location.ShouldNotBeNull());
        redirectedTo.AbsolutePath.ShouldBe("/auth/login");
        QueryHelpers.ParseQuery(redirectedTo.Query)["returnUrl"].ToString().ShouldBe(address);
    }

    public CatalogVisitorTests(ProductionFrontendFactory factory)
    {
        _factory = factory;
    }
}

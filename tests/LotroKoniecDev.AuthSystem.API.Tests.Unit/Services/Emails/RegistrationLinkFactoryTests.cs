using LotroKoniecDev.AuthSystem.API.Services.Emails;
using LotroKoniecDev.AuthSystem.API.Settings;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using NSubstitute;

namespace LotroKoniecDev.AuthSystem.API.Tests.Unit.Services.Emails;

/// <summary>
/// A link that leads nowhere must never reach a mail. The good link is in <c>EmailLinkFactoryTests</c> of the
/// integration suite, which has the real pages.
/// </summary>
public sealed class RegistrationLinkFactoryTests
{
    private readonly LinkGenerator _linkGenerator = Substitute.For<LinkGenerator>();

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_WithoutAToken_Throws(string? token)
    {
        Should.Throw<ArgumentException>(() => CreateSut().Create(token!));
    }

    [Fact]
    public void Create_ThePageIsNotRegistered_ThrowsAndNamesThePage()
    {
        // Arrange
        _linkGenerator
            .GetUriByAddress(
                Arg.Any<RouteValuesAddress>(),
                Arg.Any<RouteValueDictionary>(),
                Arg.Any<string>(),
                Arg.Any<HostString>(),
                Arg.Any<PathString>(),
                Arg.Any<FragmentString>(),
                Arg.Any<LinkOptions?>())
            .Returns((string?)null);

        // Act
        InvalidOperationException exception =
            Should.Throw<InvalidOperationException>(() => CreateSut().Create("sealed"));

        // Assert
        exception.Message.ShouldContain("/Account/CompleteRegistration");
    }

    private RegistrationLinkFactory CreateSut() =>
        new(
            _linkGenerator,
            Microsoft.Extensions.Options.Options.Create(new OpenIddictSettings { Issuer = "https://auth.test" }));
}

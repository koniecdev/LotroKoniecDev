using LotroKoniecDev.Frontend.Settings;
using Microsoft.Extensions.DependencyInjection;
using InstallComponent = LotroKoniecDev.Frontend.Components.Pages.Install.Install;

namespace LotroKoniecDev.Frontend.Tests.Unit.Snapshots;

/// <summary>
/// Pins the whole install page (#1650); <c>InstallTests</c> checks the parts the owner's decisions rest on. A
/// new verified file here means the guide players follow changed.
/// </summary>
public sealed class InstallMarkupSnapshotTests : BunitContext
{
    [Fact]
    public async Task Render_MatchesTheInstallPageMarkup()
    {
        IRenderedComponent<InstallComponent> component = Render<InstallComponent>();

        await Verifier.Verify(component.Markup, "html");
    }

    public InstallMarkupSnapshotTests()
    {
        Services.AddSingleton(Microsoft.Extensions.Options.Options.Create(new AuthSystemSettings
        {
            BaseUrl = "https://localhost:5003/",
            Authority = "https://localhost:5003",
            ClientId = "lotrokoniecdev-web",
            CallbackPath = "/callback",
            SignedOutCallbackPath = "/signout-callback-oidc",
            Scopes = ["openid", "profile", "api"]
        }));
    }
}

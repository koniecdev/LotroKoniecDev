using LotroKoniecDev.Primitives.Constants;

namespace LotroKoniecDev.Tests.Unit.Tests.Core;

public sealed class SentryConstantsTests
{
    /// <summary>The privacy policy promises storage in the EU, and the region of a project is a part of its host.</summary>
    [Fact]
    public void Dsn_TheBuiltInAddress_IsAProjectInTheEuOverHttps()
    {
        Uri dsn = new(SentryConstants.Dsn);

        dsn.Scheme.ShouldBe(Uri.UriSchemeHttps);
        dsn.Host.ShouldEndWith(".ingest.de.sentry.io");
        dsn.UserInfo.ShouldNotBeEmpty();
        dsn.UserInfo.ShouldNotContain(":");
    }
}

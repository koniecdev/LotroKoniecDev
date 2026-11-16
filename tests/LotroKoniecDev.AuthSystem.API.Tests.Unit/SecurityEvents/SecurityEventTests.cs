using LotroKoniecDev.AuthSystem.Persistence.SecurityEvents;

namespace LotroKoniecDev.AuthSystem.API.Tests.Unit.SecurityEvents;

/// <summary>
/// The browser string is cut to its column, never refused, and never between the halves of a surrogate
/// pair: PostgreSQL refuses a lone half, and the change saved with the event would fail with it.
/// </summary>
public sealed class SecurityEventTests
{
    private const string Emoji = "\U0001F600";

    [Theory]
    [InlineData(511, 511)]
    [InlineData(512, 512)]
    [InlineData(513, 512)]
    public void Create_WithAPlainBrowserString_CutsItToTheColumn(int length, int expectedLength)
    {
        SecurityEvent securityEvent = CreateWithUserAgent(new string('a', length));

        securityEvent.UserAgent.ShouldNotBeNull().Length.ShouldBe(expectedLength);
    }

    [Theory]
    [InlineData(510, 512)]
    [InlineData(511, 511)]
    [InlineData(512, 512)]
    public void Create_WithASurrogatePairNearTheCut_NeverKeepsHalfOfIt(int prefixLength, int expectedLength)
    {
        SecurityEvent securityEvent = CreateWithUserAgent(new string('a', prefixLength) + Emoji + "tail");

        string stored = securityEvent.UserAgent.ShouldNotBeNull();
        stored.Length.ShouldBe(expectedLength);
        char.IsHighSurrogate(stored[^1]).ShouldBeFalse();
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_WithNoBrowserString_StoresNone(string? userAgent)
    {
        CreateWithUserAgent(userAgent).UserAgent.ShouldBeNull();
    }

    private static SecurityEvent CreateWithUserAgent(string? userAgent) =>
        SecurityEvent.Create(
            Guid.NewGuid(),
            SecurityEventKind.SignInRefused,
            SecurityEventActor.Visitor,
            DateTimeOffset.UtcNow,
            ipAddress: null,
            userAgent,
            maskedEmail: null,
            maskedNewEmail: null,
            reason: SecurityEventReason.WrongPassword);
}

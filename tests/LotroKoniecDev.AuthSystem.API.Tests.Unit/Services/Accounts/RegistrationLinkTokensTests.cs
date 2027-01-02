using LotroKoniecDev.AuthSystem.API.Services.Accounts;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Time.Testing;
using Shouldly;

namespace LotroKoniecDev.AuthSystem.API.Tests.Unit.Services.Accounts;

public sealed class RegistrationLinkTokensTests
{
    private const string Email = "frodo@shire.me";

    private static readonly DateTimeOffset Now = new(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset DocumentsAcceptedAt = Now - TimeSpan.FromMinutes(3);

    private readonly EphemeralDataProtectionProvider _dataProtectionProvider = new();
    private readonly FakeTimeProvider _timeProvider = new(Now);

    [Fact]
    public void Read_AFreshToken_ReturnsTheAddressAndTheTimeOfTheConsents()
    {
        RegistrationLinkTokens tokens = CreateSut();

        RegistrationLink? link = tokens.Read(tokens.Create(Email, DocumentsAcceptedAt));

        link.ShouldBe(new RegistrationLink(Email, DocumentsAcceptedAt));
    }

    /// <summary>
    /// The mail says 24 hours (owner decision on #1151).
    /// </summary>
    [Theory]
    [InlineData(24 * 60 * 60 - 1, true)]
    [InlineData(24 * 60 * 60, false)]
    [InlineData(48 * 60 * 60, false)]
    public void Read_ATokenOfThisAge_WorksOnlyForADay(int ageInSeconds, bool works)
    {
        RegistrationLinkTokens tokens = CreateSut();
        string token = tokens.Create(Email, DocumentsAcceptedAt);
        _timeProvider.Advance(TimeSpan.FromSeconds(ageInSeconds));

        RegistrationLink? link = tokens.Read(token);

        (link is not null).ShouldBe(works);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("not a token")]
    [InlineData("CfDJ8AAAAAAA")]
    public void Read_ATextWeNeverMade_ReturnsNothing(string? token)
    {
        CreateSut().Read(token).ShouldBeNull();
    }

    [Fact]
    public void Read_ATokenWithOneCharacterChanged_ReturnsNothing()
    {
        RegistrationLinkTokens tokens = CreateSut();
        string token = tokens.Create(Email, DocumentsAcceptedAt);
        int middle = token.Length / 2;
        char other = token[middle] == 'A' ? 'B' : 'A';

        tokens.Read(token[..middle] + other + token[(middle + 1)..]).ShouldBeNull();
    }

    /// <summary>
    /// Every other secret of this server comes from the same keys, such as the cookie behind a used link.
    /// </summary>
    [Fact]
    public void Read_AValueProtectedForAnotherPurpose_ReturnsNothing()
    {
        string foreignToken = _dataProtectionProvider.CreateProtector("another purpose")
            .Protect("""{"Email":"frodo@shire.me","DocumentsAcceptedAt":"2027-01-02T12:00:00+00:00","ExpiresAt":"2099-01-01T00:00:00+00:00"}""");

        CreateSut().Read(foreignToken).ShouldBeNull();
    }

    [Fact]
    public void Create_TheToken_DoesNotShowTheAddress()
    {
        string token = CreateSut().Create(Email, DocumentsAcceptedAt);

        token.ShouldNotContain("frodo");
        Uri.EscapeDataString(token).ShouldBe(token);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_WithoutAnAddress_Throws(string? email)
    {
        Should.Throw<ArgumentException>(() => CreateSut().Create(email!, DocumentsAcceptedAt));
    }

    private RegistrationLinkTokens CreateSut() => new(_dataProtectionProvider, _timeProvider);
}

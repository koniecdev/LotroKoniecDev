using LotroKoniecDev.TranslationSystem.API.Parsing.Companion;
using LotroKoniecDev.Tests.Shared;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslationAggregate.ValueObjects;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Parsing.Companion;

public sealed class CompanionTokenParserTests
{
    [Theory]
    [InlineData("key:620767095:228870261", 620767095, 228870261L)]
    [InlineData("key:1:0", 1, 0L)]
    [InlineData("key:2147483647:9223372036854775807", int.MaxValue, long.MaxValue)]
    public void TryParse_WithWellFormedToken_ShouldReturnBothNumbers(string value, int fileId, long gossipId)
    {
        // Act
        bool parsed = CompanionTokenParser.TryParse(value, out FragmentKey? key);

        // Assert
        parsed.ShouldBeTrue();
        key.ShouldNotBeNull();
        key.FileId.ShouldBe(fileId);
        key.GossipId.ShouldBe(gossipId);
    }

    [Theory]
    [InlineData("")]
    [InlineData("The Bird and Baby")]
    [InlineData("620767095:228870261")]
    [InlineData("key:")]
    [InlineData("key::")]
    [InlineData("key:620767095")]
    [InlineData("key:620767095:")]
    [InlineData("key::228870261")]
    [InlineData("key:620767095:228870261:1")]
    [InlineData("key:620767095:228870261 ")]
    [InlineData(" key:620767095:228870261")]
    [InlineData("key: 620767095:228870261")]
    [InlineData("key:620767095: 228870261")]
    [InlineData("Key:620767095:228870261")]
    [InlineData("key:+620767095:228870261")]
    [InlineData("key:620767095:+228870261")]
    [InlineData("key:-620767095:228870261")]
    [InlineData("key:620767095:-228870261")]
    [InlineData("key:0:228870261")]
    [InlineData("key:0x25000025:228870261")]
    [InlineData("key:620,767,095:228870261")]
    [InlineData("key:2147483648:228870261")]
    [InlineData("key:620767095:9223372036854775808")]
    public void TryParse_WithAnythingElse_ShouldReturnFalse(string value)
    {
        // Act
        bool parsed = CompanionTokenParser.TryParse(value, out FragmentKey? key);

        // Assert
        parsed.ShouldBeFalse();
        key.ShouldBeNull();
    }

    [Theory]
    [MemberData(nameof(NaughtyStringCases.NonAsciiDigits), MemberType = typeof(NaughtyStringCases))]
    public void TryParse_WithNonAsciiDigits_ShouldReturnFalse(string digits)
    {
        // Act
        bool parsedAsFileId = CompanionTokenParser.TryParse($"key:{digits}:228870261", out _);
        bool parsedAsGossipId = CompanionTokenParser.TryParse($"key:620767095:{digits}", out _);

        // Assert
        parsedAsFileId.ShouldBeFalse();
        parsedAsGossipId.ShouldBeFalse();
    }

    [Fact]
    public void TryParse_WithNull_ShouldThrow()
    {
        // Act & Assert
        Should.Throw<ArgumentNullException>(() => CompanionTokenParser.TryParse(null!, out _)).ParamName.ShouldBe("value");
    }
}

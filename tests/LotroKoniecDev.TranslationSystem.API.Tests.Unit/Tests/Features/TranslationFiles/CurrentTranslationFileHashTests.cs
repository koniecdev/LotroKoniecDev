using LotroKoniecDev.TranslationSystem.API.Features.TranslationFiles;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Features.TranslationFiles;

public sealed class CurrentTranslationFileHashTests
{
    private const string Language = "pl";
    private const string OlderHash = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";
    private const string NewerHash = "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";
    private const string NewestHash = "CCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCCC";

    private readonly CurrentTranslationFileHash _currentHash = new();

    [Fact]
    public void Find_WhenNothingIsHeld_ShouldReturnNull()
    {
        // Act
        string? held = _currentHash.Find(Language);

        // Assert
        held.ShouldBeNull();
    }

    [Fact]
    public void HoldIfNone_WhenNothingIsHeld_ShouldHoldTheHash()
    {
        // Act
        string returned = _currentHash.HoldIfNone(Language, OlderHash);

        // Assert
        returned.ShouldBe(OlderHash);
        _currentHash.Find(Language).ShouldBe(OlderHash);
    }

    [Fact]
    public void HoldIfNone_AfterARebuildSetANewerHash_ShouldKeepAndReturnTheNewerOne()
    {
        // Arrange
        _currentHash.Set(Language, NewerHash);

        // Act
        string returned = _currentHash.HoldIfNone(Language, OlderHash);

        // Assert
        returned.ShouldBe(NewerHash);
        _currentHash.Find(Language).ShouldBe(NewerHash);
    }

    [Fact]
    public void Set_WhenAnOlderHashIsHeld_ShouldReplaceIt()
    {
        // Arrange
        _currentHash.HoldIfNone(Language, OlderHash);

        // Act
        _currentHash.Set(Language, NewerHash);

        // Assert
        _currentHash.Find(Language).ShouldBe(NewerHash);
    }

    [Fact]
    public void ReplaceIfStillHeld_WhenTheAskedHashIsHeld_ShouldHoldTheStoredOne()
    {
        // Arrange
        _currentHash.Set(Language, OlderHash);

        // Act
        _currentHash.ReplaceIfStillHeld(Language, askedHash: OlderHash, storedHash: NewerHash);

        // Assert
        _currentHash.Find(Language).ShouldBe(NewerHash);
    }

    [Fact]
    public void ReplaceIfStillHeld_AfterARebuildSetANewerHash_ShouldKeepThatOne()
    {
        // Arrange: the rebuild finished after the download had read the database.
        _currentHash.Set(Language, NewestHash);

        // Act
        _currentHash.ReplaceIfStillHeld(Language, askedHash: OlderHash, storedHash: NewerHash);

        // Assert
        _currentHash.Find(Language).ShouldBe(NewestHash);
    }

    [Fact]
    public void Set_ForOneLanguage_ShouldLeaveAnotherLanguageAsItWas()
    {
        // Arrange
        _currentHash.Set("de", OlderHash);

        // Act
        _currentHash.Set(Language, NewerHash);

        // Assert
        _currentHash.Find("de").ShouldBe(OlderHash);
    }
}

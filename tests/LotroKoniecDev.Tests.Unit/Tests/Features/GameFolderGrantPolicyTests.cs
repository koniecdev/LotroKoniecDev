using LotroKoniecDev.Application.Features.GameFolderAccess;

namespace LotroKoniecDev.Tests.Unit.Tests.Features;

/// <summary>Which folders the app never asks write rights for, by what Windows says about them (#1707).</summary>
public sealed class GameFolderGrantPolicyTests
{
    private const string GameFile = @"C:\Program Files (x86)\StandingStoneGames\The Lord of the Rings Online\client_local_English.dat";

    [Theory]
    [InlineData(GameFile)]
    [InlineData(@"D:\Games\LOTRO\client_local_English.dat")]
    [InlineData(@"D:\LOTRO\CLIENT_LOCAL_ENGLISH.DAT")]
    [InlineData(@"C:\WindowsGames\client_local_English.dat")]
    [InlineData(@"D:\Program Files\LOTRO\client_local_English.dat")]
    public void FindRefusal_AnAdministratorsGameFolder_AllowsTheQuestion(string gameFilePath)
    {
        // Act
        GameFolderRefusal? refusal = GameFolderGrantPolicy.FindRefusal(Facts(gameFilePath));

        // Assert
        refusal.ShouldBeNull();
    }

    [Theory]
    [InlineData(@"\\nas\games\LOTRO\client_local_English.dat", GameFolderRefusal.NotOnDriveLetter)]
    [InlineData(@"Volume{0b0e}\LOTRO\client_local_English.dat", GameFolderRefusal.NotOnDriveLetter)]
    [InlineData(@"C:\client_local_English.dat", GameFolderRefusal.DriveRoot)]
    [InlineData(@"C:\Program Files\client_local_English.dat", GameFolderRefusal.ProgramFilesFolder)]
    [InlineData(@"C:\program files (x86)\client_local_English.dat", GameFolderRefusal.ProgramFilesFolder)]
    [InlineData(@"D:\Program Files\client_local_English.dat", GameFolderRefusal.ProgramFilesFolder)]
    [InlineData(@"C:\Windows\client_local_English.dat", GameFolderRefusal.WindowsFolder)]
    [InlineData(@"C:\WINDOWS\System32\drivers\client_local_English.dat", GameFolderRefusal.WindowsFolder)]
    public void FindRefusal_AFolderThatIsNotTheGames_NamesTheReason(string gameFilePath, GameFolderRefusal expected)
    {
        // Act: everything else about the folder is fine, so only its path can be the reason.
        GameFolderRefusal? refusal = GameFolderGrantPolicy.FindRefusal(Facts(gameFilePath));

        // Assert
        refusal.ShouldBe(expected);
    }

    [Theory]
    [InlineData(@"C:\Games\LOTRO \client_local_English.dat")]
    [InlineData(@"C:\ProgramData \client_local_English.dat")]
    [InlineData(@"C:\Program Files \client_local_English.dat")]
    [InlineData(@"C:\Windows \client_local_English.dat")]
    [InlineData(@"C:\Games\LOTRO.\client_local_English.dat")]
    [InlineData(@"C:\A.\B\client_local_English.dat")]
    [InlineData(@"C:\Games\CON\client_local_English.dat")]
    [InlineData(@"C:\Games\nul.txt\client_local_English.dat")]
    [InlineData(@"C:\Games\COM1 \client_local_English.dat")]
    [InlineData(@"C:\Games\LOTRO\client_local_English.dat.")]
    public void FindRefusal_APathPartWindowsCanReadAsAnotherName_IsRefused(string gameFilePath)
    {
        // Act
        GameFolderRefusal? refusal = GameFolderGrantPolicy.FindRefusal(Facts(gameFilePath));

        // Assert
        refusal.ShouldBe(GameFolderRefusal.AmbiguousName);
    }

    [Theory]
    [InlineData(@"C:\Games\CONSOLE\client_local_English.dat")]
    [InlineData(@"C:\Games\.lotro\client_local_English.dat")]
    [InlineData(@"C:\Games\LOTRO 2\client_local_English.dat")]
    public void FindRefusal_ANameThatOnlyLooksSpecial_AllowsTheQuestion(string gameFilePath)
    {
        // Act
        GameFolderRefusal? refusal = GameFolderGrantPolicy.FindRefusal(Facts(gameFilePath));

        // Assert
        refusal.ShouldBeNull();
    }

    [Theory]
    [InlineData(@"C:\Program Files (x86)\LOTRO\LotroLauncher.exe")]
    [InlineData(@"C:\Program Files (x86)\LOTRO\client_local_English.dat:stream")]
    [InlineData(@"C:\Program Files (x86)\LOTRO\client_local_English.dat.backup")]
    public void FindRefusal_ALinkNamedLikeTheGameFileLeadsToAnotherFile_IsNotAGameFolder(string resolvedPath)
    {
        // Act: the file-only choice would otherwise open this file to every program.
        GameFolderRefusal? refusal = GameFolderGrantPolicy.FindRefusal(Facts(resolvedPath));

        // Assert
        refusal.ShouldBe(GameFolderRefusal.NotAGameFolder);
    }

    [Fact]
    public void FindRefusal_NoLauncherNextToTheGameFile_IsNotAGameFolder()
    {
        // Act
        GameFolderRefusal? refusal = GameFolderGrantPolicy.FindRefusal(Facts(GameFile) with { HasLauncher = false });

        // Assert
        refusal.ShouldBe(GameFolderRefusal.NotAGameFolder);
    }

    [Fact]
    public void FindRefusal_AnAdministratorsTree_AllowsTheQuestion()
    {
        // Act
        GameFolderRefusal? refusal = GameFolderGrantPolicy.FindRefusal(Tree());

        // Assert
        refusal.ShouldBeNull();
    }

    [Fact]
    public void FindRefusal_ATreeAnotherAccountOwnsAPartOf_IsRefused()
    {
        // Act: its owner can fill it with links and then take away the right to write there.
        GameFolderRefusal? refusal = GameFolderGrantPolicy.FindRefusal(Tree() with { IsOwnedByAdministrators = false });

        // Assert
        refusal.ShouldBe(GameFolderRefusal.NotOwnedByAdministrators);
    }

    [Fact]
    public void FindRefusal_ATreeWithALinkInside_IsRefused()
    {
        // Act: the owner of a junction chose where it leads.
        GameFolderRefusal? refusal = GameFolderGrantPolicy.FindRefusal(Tree() with { HoldsALink = true });

        // Assert
        refusal.ShouldBe(GameFolderRefusal.HoldsALink);
    }

    [Theory]
    [InlineData(@"C:\Games\LOTRO\screenshots ")]
    [InlineData(@"C:\Games\LOTRO\raw\en.")]
    [InlineData(@"C:\Games\LOTRO\AUX")]
    public void FindRefusal_AFolderInsideWithANameWindowsCanReadTwice_IsRefused(string subfolder)
    {
        // Act
        GameFolderRefusal? refusal = GameFolderGrantPolicy.FindRefusal(Tree() with { Subfolders = [@"C:\Games\LOTRO\raw", subfolder] });

        // Assert
        refusal.ShouldBe(GameFolderRefusal.AmbiguousName);
    }

    [Fact]
    public void Folder_AGameFile_IsThePathUpToTheFile()
    {
        // Act
        string folder = Facts(GameFile).Folder;

        // Assert
        folder.ShouldBe(@"C:\Program Files (x86)\StandingStoneGames\The Lord of the Rings Online");
    }

    private static GameFolderTree Tree() => new(IsOwnedByAdministrators: true, HoldsALink: false, Subfolders: [@"C:\Games\LOTRO\raw"]);

    private static GameFolderFacts Facts(string gameFilePath) =>
        new(gameFilePath, @"C:\Windows", HasLauncher: true);
}

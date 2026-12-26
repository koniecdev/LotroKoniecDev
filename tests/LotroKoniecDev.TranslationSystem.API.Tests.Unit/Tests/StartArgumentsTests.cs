namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests;

public sealed class StartArgumentsTests
{
    public static TheoryData<string[]> NormalStarts =>
    [
        [],
        ["--environment=Testing"],
        ["--urls=http://localhost:5000", "--environment=Testing"],
        ["/urls=http://localhost:5000"],
        ["urls=http://localhost:5000"],
        ["--urls", "http://localhost:5000"],
        ["/urls", "http://localhost:5000"],
        ["--contentRoot=/srv/mark-nothing-to-translate"]
    ];

    public static TheoryData<string[]> MistypedStarts =>
    [
        ["--mark-nothing-to-translate"],
        ["-mark-nothing-to-translate"],
        ["/mark-nothing-to-translate"],
        ["--mark-nothing-to-translate=true"],
        ["mark-nothing-to-translate=true"],
        ["--mark-nothing-to-translate", "true"],
        ["/mark-nothing-to-translate=true"],
        ["/mark-nothing-to-translate", "true"],
        ["Mark-Nothing-To-Translate"],
        ["mark-nothing-to-translate", "--environment=Testing"],
        ["--environment=Testing", "mark-nothing-to-translate"],
        ["--environment=Testing", "--MARK-nothing-to-translate"],
        ["--environment=Testing", "/MARK-nothing-to-translate=true"],
        ["mark-nothing-to-translate "],
        ["mark-nothing"],
        ["mark-nothing", "to-translate"],
        ["-x"],
        ["-x", "value"],
        ["--urls"],
        ["/urls"],
        [""]
    ];

    [Fact]
    public void Read_TheWordAlone_ShouldStartTheStep()
    {
        // Act
        StartMode mode = StartArguments.Read(["mark-nothing-to-translate"]);

        // Assert
        mode.ShouldBe(StartMode.MarkNothingToTranslate);
    }

    [Theory]
    [MemberData(nameof(NormalStarts))]
    public void Read_NoArgumentOrASetting_ShouldStartTheWebServer(string[] args)
    {
        // Act
        StartMode mode = StartArguments.Read(args);

        // Assert
        mode.ShouldBe(StartMode.WebServer);
    }

    [Theory]
    [MemberData(nameof(MistypedStarts))]
    public void Read_AnArgumentThatDotNetWouldIgnoreOrTheWordInAnotherForm_ShouldBeRefused(string[] args)
    {
        // Act
        StartMode mode = StartArguments.Read(args);

        // Assert
        mode.ShouldBe(StartMode.Refused);
    }
}

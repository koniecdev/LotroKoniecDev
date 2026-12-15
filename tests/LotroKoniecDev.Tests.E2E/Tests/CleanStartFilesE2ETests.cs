using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Infrastructure.Storage;

namespace LotroKoniecDev.Tests.E2E.Tests;

/// <summary>
/// The clean start's check of a whole game file against the real DAT (spec 0022). The test only reads the file,
/// so it reads the one in <c>TestData</c> and needs no copy.
/// </summary>
[Collection("E2E")]
public sealed class CleanStartFilesE2ETests
{
    private readonly E2ETestFixture _fixture;

    [SkippableFact]
    public void Inspect_TheRealGameFile_ReadsARecordedLengthEqualToItsLength()
    {
        Skip.If(!_fixture.IsDatFileAvailable, "DAT file not found in TestData/");

        // Arrange
        CleanStartFiles sut = new();

        // Act
        CleanStartFileState state = sut.Inspect(_fixture.DatFilePath);

        // Assert
        state.GameFileRecordedLength.ShouldBe(new FileInfo(_fixture.DatFilePath).Length);
    }

    public CleanStartFilesE2ETests(E2ETestFixture fixture)
    {
        _fixture = fixture;
    }
}

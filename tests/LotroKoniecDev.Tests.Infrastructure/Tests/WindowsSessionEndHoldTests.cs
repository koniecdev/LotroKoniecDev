using LotroKoniecDev.DesktopApp;
using Microsoft.Extensions.Logging.Abstractions;

namespace LotroKoniecDev.Tests.Infrastructure.Tests;

/// <summary>
/// The shutdown hold must never fail a run or keep the busy gate (#42). Whether Windows shows the
/// reason is checked by hand on Windows, because it needs a real session end.
/// </summary>
public sealed class WindowsSessionEndHoldTests
{
    [Fact]
    public void BeginAndEnd_WithNoAppWindow_DoNotThrow()
    {
        // Arrange: no Avalonia app runs in this test process, so there is no main window to hold with.
        WindowsSessionEndHold sut = new(NullLogger<WindowsSessionEndHold>.Instance);

        // Act
        Exception? thrown = Record.Exception(() =>
        {
            sut.Begin("Trwa nakładanie spolszczenia");
            sut.End();
        });

        // Assert
        thrown.ShouldBeNull();
    }
}

# LotroKoniecDev.DesktopApp.Tests.Unit

Unit tests of the desktop app's windows and view models, on Avalonia's headless platform, so they run on
every OS. The rules all suites share are in [`tests/CLAUDE.md`](../CLAUDE.md).

## Look at a changed window

`/ticket` step 7 asks for a picture of a changed window (#1934). The normal test session draws no text,
so a look starts its own session with the real drawing engine, on Linux too. Write it in `Look/`. Git
ignores that folder and only `-p:Look=true` compiles it, so it reaches no commit and no other test run.

```csharp
using Avalonia;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using LotroKoniecDev.DesktopApp.Presentation;
using LotroKoniecDev.DesktopApp.Presentation.Consent;
using LotroKoniecDev.DesktopApp.Tests.Unit.Shared;

namespace LotroKoniecDev.DesktopApp.Tests.Unit.Look;

[Collection("Look")]
public sealed class ConsentLook
{
    [Fact]
    public async Task Look()
    {
        string file = Path.Combine(Environment.GetEnvironmentVariable("LOOK_DIR")!, "consent.png");
        using HeadlessUnitTestSession session = HeadlessUnitTestSession.StartNew(typeof(ConsentLook));

        await session.Dispatch(
            () =>
            {
                ConsentWindow window = new() { DataContext = new ViewModelBuilder().ConsentQuestion() };
                window.Show();
                window.CaptureRenderedFrame()!.Save(file, new PngBitmapEncoderOptions());
                window.Close();
            },
            CancellationToken.None);
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .WithInterFont()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });
}
```

```bash
mkdir -p <folder> && LOOK_DIR=<folder> dotnet test tests/LotroKoniecDev.DesktopApp.Tests.Unit -p:Look=true --filter "FullyQualifiedName~.Look."
```

- Give each window or state its own fact, in this class or in another one.
- Every look class carries `[Collection("Look")]`. Without it xUnit runs two classes at the same time, and
  all of them fail with "Unable to locate 'Avalonia.Platform.IAssetLoader'" or "a different thread owns
  it", because Avalonia runs one app at a time.
- `Tests/` shows how to build the other windows and their states.
- A Windows message box is not an Avalonia window, so this cannot draw it.

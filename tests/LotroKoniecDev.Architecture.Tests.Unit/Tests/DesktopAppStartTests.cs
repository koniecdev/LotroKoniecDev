using LotroKoniecDev.Architecture.Tests.Unit.Shared;
using NetArchTest.Rules;

namespace LotroKoniecDev.Architecture.Tests.Unit.Tests;

/// <summary>
/// The desktop app runs its update in the start window, before anything of the main window is built,
/// so a fault in the main window's code can never stop the next update (spec 0016, owner decision of
/// 2026-12-08 on #1679). The start window's code reaches none of the main window's types.
/// </summary>
public sealed class DesktopAppStartTests
{
    private const string StartNamespace = Namespaces.DesktopAppPresentation + ".Start";

    private const string ViewModelsNamespace = Namespaces.DesktopAppPresentation + ".ViewModels";

    /// <summary>The one type the start window shares with the main window: the progress bar both show.</summary>
    private const string SharedProgressBar = ViewModelsNamespace + ".ProgressBarViewModel";

    [Fact]
    public void StartWindowNamespace_Dependencies_ReachNoCodeOfTheMainWindow()
    {
        TestResult result = Types.InAssembly(ProductionAssemblies.DesktopAppPresentation)
            .That()
            .ResideInNamespace(StartNamespace)
            .Should()
            .NotHaveDependencyOnAny(MainWindowCode())
            .GetResult();

        result.IsSuccessful.ShouldBeTrue(
            $"The start window runs the update before the main window is built, so it must not need its code:{result.Describe()}");
    }

    [Fact]
    public void StartWindowNamespace_Types_AreFound()
    {
        // A renamed namespace would leave the rule above with nothing to check, which passes.
        Types.InAssembly(ProductionAssemblies.DesktopAppPresentation)
            .That()
            .ResideInNamespace(StartNamespace)
            .GetTypes()
            .Select(type => type.Name)
            .ShouldContain("StartWindowViewModel");
    }

    [Fact]
    public void MainWindowCode_TheViewModels_AreFoundWithoutTheSharedProgressBar()
    {
        // A moved view model namespace would shrink the rule above to the two folders.
        string[] code = MainWindowCode();

        code.ShouldContain(ViewModelsNamespace + ".MainWindowViewModel");
        code.ShouldNotContain(SharedProgressBar);
    }

    /// <summary>
    /// The main window's folders, and every view model but the shared bar, read from the assembly, so a
    /// new view model of the main window is covered with no change here.
    /// </summary>
    private static string[] MainWindowCode() =>
    [
        Namespaces.DesktopAppPresentation + ".Views",
        Namespaces.DesktopAppPresentation + ".Settings",
        .. ProductionAssemblies.DesktopAppPresentation.GetTypes()
            .Where(type => type.Namespace == ViewModelsNamespace && type.DeclaringType is null)
            .Select(type => type.FullName!)
            .Where(name => name != SharedProgressBar)
    ];
}

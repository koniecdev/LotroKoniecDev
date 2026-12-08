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

    private static readonly string[] MainWindowCode =
    [
        Namespaces.DesktopAppPresentation + ".Views",
        Namespaces.DesktopAppPresentation + ".Settings",
        Namespaces.DesktopAppPresentation + ".ViewModels.MainWindowViewModel",
        Namespaces.DesktopAppPresentation + ".ViewModels.GameFolderViewModel",
        Namespaces.DesktopAppPresentation + ".ViewModels.GameFolderCandidateViewModel",
        Namespaces.DesktopAppPresentation + ".ViewModels.PatchAndPlayViewModel",
        Namespaces.DesktopAppPresentation + ".ViewModels.SettingsViewModel",
        Namespaces.DesktopAppPresentation + ".ViewModels.OperationGate"
    ];

    [Fact]
    public void StartWindowNamespace_Dependencies_ReachNoCodeOfTheMainWindow()
    {
        TestResult result = Types.InAssembly(ProductionAssemblies.DesktopAppPresentation)
            .That()
            .ResideInNamespace(StartNamespace)
            .Should()
            .NotHaveDependencyOnAny(MainWindowCode)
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
}

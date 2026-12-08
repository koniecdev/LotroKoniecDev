using LotroKoniecDev.Application;
using LotroKoniecDev.Application.Abstractions.Messaging;
using LotroKoniecDev.Application.Extensions;
using LotroKoniecDev.DesktopApp;
using LotroKoniecDev.DesktopApp.Presentation.Start;
using LotroKoniecDev.DesktopApp.Presentation.ViewModels;
using Microsoft.Extensions.DependencyInjection;

namespace LotroKoniecDev.Tests.Infrastructure.Tests;

/// <summary>
/// The desktop app's composition root with the real Windows adapters (#41). It lives here because the
/// exe is x86 Windows, like this suite, so no Linux runner can load it.
/// </summary>
public sealed class DesktopAppDependencyInjectionTests
{
    private static readonly Type[] HandlerInterfaceDefinitions = [typeof(ICommandHandler<,>), typeof(IQueryHandler<,>)];

    /// <summary>
    /// Every handler Application registers, read from its own registration, so a handler added later is
    /// covered without touching this test.
    /// </summary>
    public static TheoryData<Type> PatcherHandlerInterfaces() =>
        new(new ServiceCollection()
            .AddApplicationServices()
            .Select(descriptor => descriptor.ServiceType)
            .Where(IsHandlerInterface));

    [Fact]
    public void PatcherHandlerInterfaces_FromTheApplicationRegistration_AreNotEmpty()
    {
        // A broken lookup would turn the theory below into zero cases, which xUnit reports as green.
        PatcherHandlerInterfaces().Count.ShouldBeGreaterThan(0);
    }

    [Theory]
    [MemberData(nameof(PatcherHandlerInterfaces))]
    public void BuildServiceProvider_InTheAppScope_ResolvesEveryPatcherHandler(Type handlerInterface)
    {
        // Arrange: validation is on, so building the provider is already a check of the whole graph.
        using ServiceProvider serviceProvider = DesktopAppDependencyInjection.BuildServiceProvider();
        using IServiceScope scope = serviceProvider.CreateScope();

        // Act
        object handler = scope.ServiceProvider.GetRequiredService(handlerInterface);

        // Assert
        handler.ShouldBeAssignableTo(handlerInterface);
    }

    [Fact]
    public void BuildServiceProvider_InTheAppScope_GivesTheHandlersTheMainWindowsProgressBar()
    {
        // Arrange
        using ServiceProvider serviceProvider = DesktopAppDependencyInjection.BuildServiceProvider();
        using IServiceScope scope = serviceProvider.CreateScope();

        // Act
        IProgress<OperationProgress> handlerProgress = scope.ServiceProvider.GetRequiredService<IProgress<OperationProgress>>();
        MainWindowViewModel viewModel = scope.ServiceProvider.GetRequiredService<MainWindowViewModel>();

        // Assert: what the update's install reports is what the open window shows.
        handlerProgress.ShouldBeSameAs(viewModel.Progress);
    }

    [Fact]
    public void BuildServiceProvider_WithAMainWindowThatCannotBeBuilt_StillBuildsTheStartWindowWithTheHandlersProgressBar()
    {
        // Arrange: the emergency path (owner decision of 2026-12-08 on #1679). The real graph, with the
        // main window's view model broken, as a release with a bug in it would be.
        using ServiceProvider serviceProvider = DesktopAppDependencyInjection.BuildServiceProvider(
            services => services.AddScoped<MainWindowViewModel>(_ => throw new InvalidOperationException("The main window's code is broken.")));
        using IServiceScope scope = serviceProvider.CreateScope();

        // Act
        StartWindowViewModel startWindow = scope.ServiceProvider.GetRequiredService<StartWindowViewModel>();

        // Assert: the update runs and reports to the start window's bar; the main window would have failed.
        startWindow.Progress.ShouldBeSameAs(scope.ServiceProvider.GetRequiredService<IProgress<OperationProgress>>());
        Should.Throw<InvalidOperationException>(() => scope.ServiceProvider.GetRequiredService<MainWindowViewModel>());
    }

    [Fact]
    public void BuildServiceProvider_FromTheRootProvider_RefusesTheScopedViewModel()
    {
        // Arrange
        using ServiceProvider serviceProvider = DesktopAppDependencyInjection.BuildServiceProvider();

        // Act & Assert: ValidateScopes is on (#572), which is why Program resolves from one app-wide scope.
        Should.Throw<InvalidOperationException>(() => serviceProvider.GetRequiredService<MainWindowViewModel>());
    }

    private static bool IsHandlerInterface(Type serviceType) =>
        serviceType.IsGenericType && HandlerInterfaceDefinitions.Contains(serviceType.GetGenericTypeDefinition());
}

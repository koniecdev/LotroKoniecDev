namespace LotroKoniecDev.DesktopApp.Tests.Unit.Shared;

/// <summary>
/// The app-wide scope <see cref="LotroKoniecDev.DesktopApp.Presentation.AppStart"/> resolves from, with
/// a factory per type, so a test can count or break a build of one view model.
/// </summary>
internal sealed class FakeServiceProvider : IServiceProvider
{
    private readonly Dictionary<Type, Func<object>> _factories = [];

    public FakeServiceProvider Add<T>(Func<T> factory)
        where T : class
    {
        _factories[typeof(T)] = factory;
        return this;
    }

    public object? GetService(Type serviceType) =>
        _factories.TryGetValue(serviceType, out Func<object>? factory) ? factory() : null;
}

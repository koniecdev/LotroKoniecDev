using System.Runtime.CompilerServices;
using DotNet.Testcontainers.Configurations;

namespace LotroKoniecDev.Tests.Shared;

/// <summary>
/// Testcontainers waits one hour for a container that never becomes ready, and prints nothing while it
/// waits (#1471). With this limit the tests that need the container fail with a timeout instead. A value
/// set in the environment wins.
/// </summary>
internal static class ContainerStartLimit
{
    [ModuleInitializer]
    internal static void Initialize()
    {
        TestcontainersSettings.WaitStrategyTimeout ??= TimeSpan.FromMinutes(3);
    }
}

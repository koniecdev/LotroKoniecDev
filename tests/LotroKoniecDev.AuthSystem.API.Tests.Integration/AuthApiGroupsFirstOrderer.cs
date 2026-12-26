using LotroKoniecDev.AuthSystem.API.Tests.Integration;
using Xunit.Abstractions;

[assembly: TestCollectionOrderer(
    $"LotroKoniecDev.AuthSystem.API.Tests.Integration.{nameof(AuthApiGroupsFirstOrderer)}",
    "LotroKoniecDev.AuthSystem.API.Tests.Integration")]

namespace LotroKoniecDev.AuthSystem.API.Tests.Integration;

/// <summary>
/// Starts the "AuthApi" groups before the other collections. xUnit runs one collection per processor and
/// picks a random order, so on a machine with few cores a long group could wait behind the message broker
/// classes. It also keeps the brokers from starting beside all the groups there (#1856).
/// </summary>
internal sealed class AuthApiGroupsFirstOrderer : ITestCollectionOrderer
{
    public IEnumerable<ITestCollection> OrderTestCollections(IEnumerable<ITestCollection> testCollections) =>
        testCollections.OrderByDescending(IsGroup);

    private static bool IsGroup(ITestCollection collection) =>
        collection.DisplayName.StartsWith(AuthApiCollectionFactory.GroupNamePrefix, StringComparison.Ordinal);
}

using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using LotroKoniecDev.AuthSystem.API.Tests.Integration;
using Xunit.Abstractions;
using Xunit.Sdk;

// -1 means no limit on the collections that run at once. By default xUnit runs one per processor, so on a
// machine with few cores a whole group can wait behind the message broker classes.
[assembly: CollectionBehavior(
    $"LotroKoniecDev.AuthSystem.API.Tests.Integration.{nameof(AuthApiCollectionFactory)}",
    "LotroKoniecDev.AuthSystem.API.Tests.Integration",
    MaxParallelThreads = -1)]

namespace LotroKoniecDev.AuthSystem.API.Tests.Integration;

/// <summary>
/// Splits the "AuthApi" collection into groups that run at the same time (#1621). xUnit builds a new
/// <see cref="AuthSystemApiFactory"/> for each group, so a group has its own server and its own database.
/// The name of a test class decides its group, so a new class needs no choice.
/// </summary>
internal sealed class AuthApiCollectionFactory : IXunitTestCollectionFactory
{
    private const string SharedCollectionName = "AuthApi";

    private const int GroupCount = 4;

    /// <summary>
    /// Any value works. This one gave groups of about the same length for the measured times of the classes.
    /// </summary>
    private const string Seed = "482";

    private readonly ITestAssembly _testAssembly;
    private readonly CollectionPerClassTestCollectionFactory _defaultFactory;
    private readonly ConcurrentDictionary<int, ITestCollection> _groups = new();

    public string DisplayName => "the AuthApi collection in groups";

    public ITestCollection Get(ITypeInfo testClass)
    {
        ITestCollection collection = _defaultFactory.Get(testClass);

        return collection.DisplayName == SharedCollectionName
            ? _groups.GetOrAdd(GroupOf(testClass), CreateGroup, collection.CollectionDefinition)
            : collection;
    }

    public AuthApiCollectionFactory(ITestAssembly testAssembly, IMessageSink diagnosticMessageSink)
    {
        _testAssembly = testAssembly;
        _defaultFactory = new CollectionPerClassTestCollectionFactory(testAssembly, diagnosticMessageSink);
    }

    /// <summary>
    /// Not <see cref="string.GetHashCode()"/>, which gives another value in every process.
    /// </summary>
    private static int GroupOf(ITypeInfo testClass) =>
        SHA256.HashData(Encoding.UTF8.GetBytes(Seed + testClass.Name))[0] % GroupCount;

    private Xunit.Sdk.TestCollection CreateGroup(int group, ITypeInfo collectionDefinition) =>
        new(_testAssembly, collectionDefinition, $"{SharedCollectionName} {group + 1}");
}

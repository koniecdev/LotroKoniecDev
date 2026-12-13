namespace LotroKoniecDev.Tests.Infrastructure.Shared;

/// <summary>Environment variables belong to the whole process, so a test that changes one runs with no other test beside it.</summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class EnvironmentVariableCollection
{
    public const string Name = "Changes an environment variable";
}

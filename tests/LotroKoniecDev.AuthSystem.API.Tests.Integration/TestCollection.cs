namespace LotroKoniecDev.AuthSystem.API.Tests.Integration;

/// <summary>
/// The classes of this collection run in several groups at the same time, each with its own server and
/// database. Inside a group, one test runs at a time (<see cref="AuthApiCollectionFactory"/>).
/// </summary>
[CollectionDefinition("AuthApi")]
#pragma warning disable CA1515
public class TestCollection : ICollectionFixture<AuthSystemApiFactory>;
#pragma warning restore CA1515

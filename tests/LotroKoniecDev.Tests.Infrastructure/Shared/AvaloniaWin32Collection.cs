namespace LotroKoniecDev.Tests.Infrastructure.Shared;

[CollectionDefinition(Name)]
public sealed class AvaloniaWin32Collection : ICollectionFixture<AvaloniaWin32Fixture>
{
    public const string Name = "Avalonia on Windows";
}

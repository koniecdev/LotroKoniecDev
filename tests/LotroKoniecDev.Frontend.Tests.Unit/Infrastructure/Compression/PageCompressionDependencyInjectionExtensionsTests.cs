using System.IO.Compression;
using LotroKoniecDev.Frontend.Infrastructure.Compression;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.Compression;

public sealed class PageCompressionDependencyInjectionExtensionsTests
{
    /// <summary>The fastest level, which is the framework's default, makes a streamed page twice as big (#1568).</summary>
    [Fact]
    public void AddPageCompression_WithNoOtherSettings_PacksBothEncodingsAtTheOptimalLevel()
    {
        // Arrange
        ServiceCollection services = new();

        // Act
        services.AddPageCompression();

        // Assert
        using ServiceProvider provider = services.BuildServiceProvider();
        CompressionLevel[] levels =
        [
            provider.GetRequiredService<IOptions<BrotliCompressionProviderOptions>>().Value.Level,
            provider.GetRequiredService<IOptions<GzipCompressionProviderOptions>>().Value.Level
        ];
        levels.ShouldBe([CompressionLevel.Optimal, CompressionLevel.Optimal]);
    }
}

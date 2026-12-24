using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Options;

namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Tests.Settings;

/// <summary>
/// #1487: proves that the check of the e-mail settings is registered and runs at startup. The full matrix
/// of values lives in the unit suite's <c>EmailOptionsValidatorTests</c>.
/// </summary>
[Collection("AuthApi")]
public sealed class EmailReplyToBootTests
{
    private readonly AuthSystemApiFactory _factory;

    [Fact]
    public void Boot_WithAMalformedReplyTo_ShouldFailNamingTheSetting()
    {
        // Arrange
        using WebApplicationFactory<Program> malformedReplyToHost = _factory.WithWebHostBuilder(builder =>
        {
            builder.ConfigureAppConfiguration((_, configBuilder) =>
            {
                configBuilder.AddInMemoryCollection(new Dictionary<string, string?>
                {
                    { "Email:ReplyTo", "replies@" }
                });
            });
        });

        // Act
        OptionsValidationException exception = Should.Throw<OptionsValidationException>(() => malformedReplyToHost.CreateClient());

        // Assert
        exception.Message.ShouldContain("EmailOptions.ReplyTo", Case.Sensitive);
    }

    public EmailReplyToBootTests(AuthSystemApiFactory factory)
    {
        _factory = factory;
    }
}

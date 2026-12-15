using LotroKoniecDev.Tests.Shared;

namespace LotroKoniecDev.AuthSystem.API.Tests.Unit.Messaging;

/// <summary>
/// Every test broker runs the reference this parser finds in <c>compose.hetzner.yaml</c> (#1739), so a pin
/// it misreads would put the suites on another broker than the servers run.
/// </summary>
public sealed class RabbitMqImageTests
{
    private const string Digest = "sha256:977a6cf07ea9065116aaa40e7dc147ad25621d71a654248d36d79e5e7500be3e";

    [Theory]
    [InlineData("rabbitmq:4.3.8-management-alpine@" + Digest)]
    [InlineData("rabbitmq:4.3.8-management-alpine")]
    public void Parse_OneRabbitMqLineAmongOtherImages_ReturnsItsReference(string reference)
    {
        string compose = $$"""
            x-caddy-image: &caddy-image
              image: caddy:2.11.9-alpine@{{Digest}}
            services:
              api:
                image: ghcr.io/${IMAGE_NAMESPACE:-koniecdev}/lotrokoniecdev-tms-api:latest
              rabbitmq:
                image: {{reference}}
                restart: unless-stopped
            """;

        string parsed = RabbitMqImage.Parse(compose);

        parsed.ShouldBe(reference);
    }

    [Fact]
    public void Parse_CommentNamesAnotherRabbitMqImage_IgnoresTheComment()
    {
        string compose = $"""
            services:
              rabbitmq:
                # image: rabbitmq:3.13-management-alpine
                image: rabbitmq:4.3.8-management-alpine@{Digest}
            """;

        string parsed = RabbitMqImage.Parse(compose);

        parsed.ShouldBe($"rabbitmq:4.3.8-management-alpine@{Digest}");
    }

    [Fact]
    public void Parse_WindowsLineEndsAndTrailingSpaces_ReturnsTheBareReference()
    {
        string compose = $"services:\r\n  rabbitmq:\r\n    image: rabbitmq:4.3.8-management-alpine@{Digest}  \r\n    restart: unless-stopped\r\n";

        string parsed = RabbitMqImage.Parse(compose);

        parsed.ShouldBe($"rabbitmq:4.3.8-management-alpine@{Digest}");
    }

    [Theory]
    [InlineData("services:\n  caddy:\n    image: caddy:2.11.9-alpine\n")]
    [InlineData("services:\n  broker:\n    image: rabbitmqx:4.3.8\n")]
    [InlineData("services:\n  rabbitmq:\n    image: \"rabbitmq:4.3.8-management-alpine\"\n")]
    [InlineData("")]
    public void Parse_NoRabbitMqImageLine_Throws(string compose)
    {
        InvalidOperationException exception = Should.Throw<InvalidOperationException>(() => RabbitMqImage.Parse(compose));

        exception.Message.ShouldContain("has 0");
    }

    [Fact]
    public void Parse_TwoRabbitMqImageLines_Throws()
    {
        string compose = $"""
            services:
              rabbitmq:
                image: rabbitmq:4.3.8-management-alpine@{Digest}
              second-broker:
                image: rabbitmq:4.4.2-management-alpine@{Digest}
            """;

        InvalidOperationException exception = Should.Throw<InvalidOperationException>(() => RabbitMqImage.Parse(compose));

        exception.Message.ShouldContain("has 2");
    }

    [Theory]
    [InlineData("rabbitmq:")]
    [InlineData("rabbitmq:4.3.8-management-alpine # the broker")]
    [InlineData("rabbitmq:${RABBITMQ_TAG}")]
    [InlineData("rabbitmq:4.3.8-management-alpine@sha256:977a6cf0")]
    public void Parse_ReferenceTheScanCannotTrust_Throws(string reference)
    {
        string compose = $"services:\n  rabbitmq:\n    image: {reference}\n";

        InvalidOperationException exception = Should.Throw<InvalidOperationException>(() => RabbitMqImage.Parse(compose));

        exception.Message.ShouldContain("is not rabbitmq:<tag>");
    }
}

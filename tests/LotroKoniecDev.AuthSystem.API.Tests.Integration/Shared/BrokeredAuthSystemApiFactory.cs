using System.Globalization;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using LotroKoniecDev.AuthSystem.API.BackgroundServices;
using LotroKoniecDev.AuthSystem.Infrastructure.Messaging;
using LotroKoniecDev.Tests.Shared;
using OpenTelemetry.Metrics;
using RabbitMQ.Client;

namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Shared;

/// <summary>
/// The twin of <see cref="AuthSystemApiFactory"/> with a real broker: the real
/// <see cref="RabbitMqMessagePublisher"/> and <see cref="EmailDispatchConsumer"/> come back, and SMTP stays a
/// spy. It is the only host where the whole pipeline runs in one process.
/// </summary>
/// <remarks>
/// Production waits 30 seconds after one failure, longer than a test should wait for a mail, so the relay and
/// the consumer run on a <see cref="ShortPauseTimeProvider"/> (#1471). The relay then tries five times in the
/// first 37 seconds, and its idle sweep still takes 6 minutes, so a lost wake-up still fails a test. The
/// consumer's recovery still comes before its second look, as in production, and its log lines name
/// production's pauses.
/// </remarks>
public sealed class BrokeredAuthSystemApiFactory : AuthSystemApiFactory
{
    private const int RelayPauseDivisor = 60;
    private const int ConsumerPauseDivisor = 30;

    private static readonly TimeSpan ShortRecoveryInterval = TimeSpan.FromMilliseconds(100);

    public RabbitMqBrokerFixture Broker { get; } = new();

    /// <summary>
    /// Collects only when a test flushes the host's <see cref="MeterProvider"/>.
    /// </summary>
    internal MetricNameExporter ExportedMetrics { get; } = new();

    /// <summary>
    /// Available once <see cref="InitializeAsync"/> started the broker. Tests open their own channels with it.
    /// </summary>
    public RabbitMqOptions BrokerOptions
    {
        get
        {
            return field ?? throw new InvalidOperationException("The broker container has not been started yet.");
        }
        private set;
    }

    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        base.ConfigureWebHost(builder);

        builder.ConfigureAppConfiguration((_, configBuilder) =>
        {
            // Registered after the base's dead-port collection, so these keys win the merge.
            configBuilder.AddInMemoryCollection(new Dictionary<string, string?>
            {
                { "RabbitMq:Host", BrokerOptions.Host },
                { "RabbitMq:Port", BrokerOptions.Port.ToString(CultureInfo.InvariantCulture) },
                { "RabbitMq:Username", BrokerOptions.Username },
                { "RabbitMq:Password", BrokerOptions.Password },
                { "RabbitMq:VirtualHost", BrokerOptions.VirtualHost }
            });
        });

        builder.ConfigureTestServices(services =>
        {
            ServiceDescriptor? spyPublisher = services
                .FirstOrDefault(d => d.ServiceType == typeof(IMessagePublisher));
            if (spyPublisher is not null)
            {
                services.Remove(spyPublisher);
            }

            services.AddSingleton<IMessagePublisher, RabbitMqMessagePublisher>();

            ReplaceSingleton(services, new SpyAccountConfirmationEmailSender
            {
                DefaultWaitLimit = RabbitMqBrokerFixture.WaitLimit
            });

            services.ConfigureOpenTelemetryMeterProvider(metrics =>
                metrics.AddReader(new BaseExportingMetricReader(ExportedMetrics)));

            RemoveHostedService<OutboxRelay>(services);
            services.AddHostedService(serviceProvider => ActivatorUtilities.CreateInstance<OutboxRelay>(
                serviceProvider,
                new ShortPauseTimeProvider(RelayPauseDivisor)));

            services.AddHostedService(serviceProvider =>
            {
                ConnectionFactory connectionFactory = RabbitMqConnectionFactoryBuilder.Build(
                    serviceProvider.GetRequiredService<IOptions<RabbitMqOptions>>().Value,
                    EmailDispatchConsumer.ClientProvidedName);
                connectionFactory.NetworkRecoveryInterval = ShortRecoveryInterval;

                return new EmailDispatchConsumer(
                    connectionFactory,
                    serviceProvider.GetRequiredService<IServiceScopeFactory>(),
                    serviceProvider.GetRequiredService<EmailConsumerStatus>(),
                    new ShortPauseTimeProvider(ConsumerPauseDivisor),
                    serviceProvider.GetRequiredService<ILogger<EmailDispatchConsumer>>(),
                    EmailDispatchConsumer.ConnectBackoffs,
                    EmailDispatchConsumer.WatchInterval);
            });
        });
    }

    public override async Task InitializeAsync()
    {
        // The broker must be up before the base touches Services: building the host runs the
        // configuration callback above, which needs the container's mapped port.
        await Broker.InitializeAsync();
        BrokerOptions = Broker.BuildOptions();
        // Also before the base: once the host runs, its consumer would create the queues at the same time.
        await Broker.DeclareTopologyWhenReadyAsync();
        await base.InitializeAsync();
    }

    public override async Task DisposeAsync()
    {
        try
        {
            await base.DisposeAsync();
        }
        finally
        {
            await Broker.DisposeAsync();
        }
    }
}

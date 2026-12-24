using System.Globalization;
using System.Net.Sockets;
using System.Text;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using MimeKit;
using LotroKoniecDev.AuthSystem.Infrastructure;
using LotroKoniecDev.AuthSystem.Infrastructure.Emails;
using LotroKoniecDev.SharedKernel.Monads;
using LotroKoniecDev.Tests.Shared;
using InfrastructureEventIds = LotroKoniecDev.AuthSystem.Infrastructure.EventIds;

namespace LotroKoniecDev.AuthSystem.API.Tests.Integration.Tests.Emails;

/// <summary>
/// Sends a mail through the service as the auth API registers it, settings included, to a local SMTP
/// listener, and reads the headers of the mail that arrives.
/// </summary>
public sealed class EmailServiceTests
{
    private const string SenderEmail = "no-reply@example.com";

    private static readonly EmailBody Body = new("<p>Treść</p>", "Treść");
    private static readonly TimeSpan ReceiveTimeout = TimeSpan.FromSeconds(30);

    private readonly CapturingLoggerFactory _loggerFactory = new();

    [Fact]
    public async Task SendAsync_WithReplyToSet_NamesOnlyThatAddressForReplies()
    {
        // Arrange
        using LoopbackSmtpServer smtpServer = LoopbackSmtpServer.Start();
        await using ServiceProvider provider = BuildProvider(smtpServer.Port, "replies@example.org");
        await using AsyncServiceScope scope = provider.CreateAsyncScope();
        IEmailService emailService = scope.ServiceProvider.GetRequiredService<IEmailService>();

        // Act
        Result result = await emailService.SendAsync("player@example.com", "Potwierdź adres e-mail", Body);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        using MimeMessage received = await smtpServer.ReceivedMessageAsync.WaitAsync(ReceiveTimeout);
        received.Headers[HeaderId.ReplyTo].ShouldBe("replies@example.org");
        received.From.Mailboxes.ShouldHaveSingleItem().Address.ShouldBe(SenderEmail);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task SendAsync_WithNoReplyTo_SendsNoReplyToHeader(string? replyTo)
    {
        // Arrange
        using LoopbackSmtpServer smtpServer = LoopbackSmtpServer.Start();
        await using ServiceProvider provider = BuildProvider(smtpServer.Port, replyTo);
        await using AsyncServiceScope scope = provider.CreateAsyncScope();
        IEmailService emailService = scope.ServiceProvider.GetRequiredService<IEmailService>();

        // Act
        Result result = await emailService.SendAsync("player@example.com", "Potwierdź adres e-mail", Body);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        using MimeMessage received = await smtpServer.ReceivedMessageAsync.WaitAsync(ReceiveTimeout);
        received.Headers.Contains(HeaderId.ReplyTo).ShouldBeFalse();
        received.From.Mailboxes.ShouldHaveSingleItem().Address.ShouldBe(SenderEmail);
    }

    [Fact]
    public async Task SendAsync_WhenTheServerTakesTheMail_LogsTheSubjectOnceWithNoAddress()
    {
        // Arrange: the daily report counts the sent mails by this line (ADR-0088).
        using LoopbackSmtpServer smtpServer = LoopbackSmtpServer.Start();
        await using ServiceProvider provider = BuildProvider(smtpServer.Port, replyTo: null);
        await using AsyncServiceScope scope = provider.CreateAsyncScope();
        IEmailService emailService = scope.ServiceProvider.GetRequiredService<IEmailService>();

        // Act
        Result result = await emailService.SendAsync("player@example.com", "Potwierdź adres e-mail", Body);

        // Assert
        result.IsSuccess.ShouldBeTrue();
        CapturingLoggerFactory.LogEntry entry = SentEntries().ShouldHaveSingleItem();
        entry.Level.ShouldBe(LogLevel.Information);
        entry.Message.ShouldBe("Email with subject 'Potwierdź adres e-mail' was accepted by the mail server");
        _loggerFactory.Entries.ShouldAllBe(logged => !logged.Message.Contains("player@example.com"));
    }

    [Fact]
    public async Task SendAsync_WhenTheServerRefusesTheMail_LogsNoSentMail()
    {
        // Arrange
        using LoopbackSmtpServer smtpServer = LoopbackSmtpServer.Start(answerToTheMail: "554 refused");
        await using ServiceProvider provider = BuildProvider(smtpServer.Port, replyTo: null);
        await using AsyncServiceScope scope = provider.CreateAsyncScope();
        IEmailService emailService = scope.ServiceProvider.GetRequiredService<IEmailService>();

        // Act
        Result result = await emailService.SendAsync("player@example.com", "Potwierdź adres e-mail", Body);

        // Assert
        result.IsFailure.ShouldBeTrue();
        SentEntries().ShouldBeEmpty();
    }

    private List<CapturingLoggerFactory.LogEntry> SentEntries()
        => _loggerFactory.Entries
            .Where(entry => entry.EventId.Id == InfrastructureEventIds.EmailSent)
            .ToList();

    private ServiceProvider BuildProvider(int smtpPort, string? replyTo)
    {
        Dictionary<string, string?> settings = new()
        {
            ["Email:Host"] = "127.0.0.1",
            ["Email:Port"] = smtpPort.ToString(CultureInfo.InvariantCulture),
            ["Email:Mode"] = "None",
            ["Email:SenderEmail"] = SenderEmail,
            ["Email:Sender"] = "lotro-translator.pl",
            ["Email:MaxSendAttempts"] = "1"
        };

        if (replyTo is not null)
        {
            settings["Email:ReplyTo"] = replyTo;
        }

        ServiceCollection services = new();
        services.AddSingleton<IConfiguration>(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
        services.AddLogging();
        services.AddSingleton<ILoggerFactory>(_loggerFactory);
        services.AddInfrastructure();

        return services.BuildServiceProvider();
    }

    /// <summary>
    /// Speaks just enough SMTP to take one mail.
    /// </summary>
    private sealed class LoopbackSmtpServer : IDisposable
    {
        private readonly TcpListener _listener;

        public int Port { get; }

        public Task<MimeMessage> ReceivedMessageAsync { get; }

        public void Dispose() => _listener.Stop();

        public static LoopbackSmtpServer Start(string answerToTheMail = "250 ok")
        {
            TcpListener listener = new(IPAddress.Loopback, 0);
            listener.Start();
            return new LoopbackSmtpServer(listener, answerToTheMail);
        }

        private LoopbackSmtpServer(TcpListener listener, string answerToTheMail)
        {
            _listener = listener;
            Port = ((IPEndPoint)listener.LocalEndpoint).Port;
            ReceivedMessageAsync = ReceiveOneMessageAsync(answerToTheMail);
        }

        private async Task<MimeMessage> ReceiveOneMessageAsync(string answerToTheMail)
        {
            using TcpClient connection = await _listener.AcceptTcpClientAsync();
            await using NetworkStream stream = connection.GetStream();
            using StreamReader reader = new(stream, Encoding.ASCII);
            await using StreamWriter writer = new(stream, Encoding.ASCII);
            writer.NewLine = "\r\n";
            writer.AutoFlush = true;

            StringBuilder message = new();
            await writer.WriteLineAsync("220 ready");

            while (await reader.ReadLineAsync() is { } command)
            {
                if (command.StartsWith("QUIT", StringComparison.OrdinalIgnoreCase))
                {
                    await writer.WriteLineAsync("221 bye");
                    break;
                }

                if (command.StartsWith("DATA", StringComparison.OrdinalIgnoreCase))
                {
                    await writer.WriteLineAsync("354 go ahead");
                    while (await reader.ReadLineAsync() is { } line and not ".")
                    {
                        message.Append(line).Append("\r\n");
                    }

                    await writer.WriteLineAsync(answerToTheMail);
                    continue;
                }

                await writer.WriteLineAsync("250 ok");
            }

            using MemoryStream content = new(Encoding.ASCII.GetBytes(message.ToString()));
            return await MimeMessage.LoadAsync(content);
        }
    }
}

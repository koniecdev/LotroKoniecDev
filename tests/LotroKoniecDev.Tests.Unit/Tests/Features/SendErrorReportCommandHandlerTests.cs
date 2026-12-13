using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Features.ErrorReporting;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Primitives.Enums;
using LotroKoniecDev.Tests.Shared;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.Tests.Unit.Tests.Features;

public sealed class SendErrorReportCommandHandlerTests : IDisposable
{
    private static readonly ErrorReportPayload Payload = new(Guid.NewGuid(), "{ \"secret\": \"event\" }", "a line of the log\n");

    private readonly IErrorReportSender _sender = Substitute.For<IErrorReportSender>();
    private readonly CapturingLoggerFactory _loggerFactory = new();
    private readonly SendErrorReportCommandHandler _sut;

    public static TheoryData<string, ErrorReportPayload?> InvalidPayloads() => new()
    {
        { "no payload", null },
        { "no number", Payload with { EventId = Guid.Empty } },
        { "no event", Payload with { EventJson = string.Empty } },
        { "a log over the limit", Payload with { LogText = new string('a', DesktopLogTail.MaxBytes + 1) } },
        { "a log over the limit in bytes and not in letters", Payload with { LogText = new string('ż', DesktopLogTail.MaxBytes / 2 + 1) } },
        { "no log text at all", Payload with { LogText = null! } }
    };

    public void Dispose() => _loggerFactory.Dispose();

    [Theory]
    [MemberData(nameof(InvalidPayloads))]
    public async Task Handle_AnInvalidPayload_FailsAndNothingLeavesTheComputer(string reason, ErrorReportPayload? payload)
    {
        // Act
        Result result = await _sut.Handle(new SendErrorReportCommand(payload!), CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue(reason);
        result.Error.Type.ShouldBe(ErrorType.Validation);
        await _sender.DidNotReceiveWithAnyArgs().SendAsync(default!, default);
    }

    [Fact]
    public async Task Handle_AReportWithNoLog_IsSent()
    {
        // Arrange
        ErrorReportPayload withoutLog = Payload with { LogText = string.Empty };
        _sender.SendAsync(withoutLog, Arg.Any<CancellationToken>()).Returns(Result.Success());

        // Act
        Result result = await _sut.Handle(new SendErrorReportCommand(withoutLog), CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
    }

    [Theory]
    [InlineData("a", DesktopLogTail.MaxBytes)]
    [InlineData("ż", DesktopLogTail.MaxBytes / 2)]
    public async Task Handle_ALogAtTheLimit_IsSentBecauseTheLogsEndCanBeExactlyThatLong(string letter, int count)
    {
        // Arrange
        ErrorReportPayload fullLog = Payload with { LogText = string.Concat(Enumerable.Repeat(letter, count)) };
        _sender.SendAsync(fullLog, Arg.Any<CancellationToken>()).Returns(Result.Success());

        // Act
        Result result = await _sut.Handle(new SendErrorReportCommand(fullLog), CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task Handle_TheReceiverRefuses_GivesItsErrorBack()
    {
        // Arrange
        _sender.SendAsync(Payload, Arg.Any<CancellationToken>()).Returns(Result.Failure(DomainErrors.ErrorReport.LimitReached));

        // Act
        Result result = await _sut.Handle(new SendErrorReportCommand(Payload), CancellationToken.None);

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.ErrorReport.LimitReachedCode);
    }

    [Fact]
    public async Task Handle_NullCommand_Throws()
    {
        await Should.ThrowAsync<ArgumentNullException>(() => _sut.Handle(null!, CancellationToken.None).AsTask());
    }

    [Theory]
    [InlineData(true, "The player sent the error report")]
    [InlineData(false, "was not sent (ErrorReport.NetworkError): Sentry could not be reached: no such host")]
    public async Task Handle_AnyAnswer_LogsTheNumberAsInformationAndNeverTheReport(bool sent, string expectedText)
    {
        // Arrange
        _sender.SendAsync(Payload, Arg.Any<CancellationToken>())
            .Returns(sent ? Result.Success() : Result.Failure(DomainErrors.ErrorReport.NetworkError("no such host")));

        // Act
        await _sut.Handle(new SendErrorReportCommand(Payload), CancellationToken.None);

        // Assert
        CapturingLoggerFactory.LogEntry entry = _loggerFactory.Entries.ShouldHaveSingleItem();
        entry.Level.ShouldBe(LogLevel.Information);
        entry.Message.ShouldContain(Payload.ReportNumber);
        entry.Message.ShouldContain(expectedText);
        entry.Message.ShouldNotContain("secret");
        entry.Message.ShouldNotContain("a line of the log");
    }

    public SendErrorReportCommandHandlerTests()
    {
        _sut = new SendErrorReportCommandHandler(
            _sender,
            new SendErrorReportCommandValidator(),
            _loggerFactory.CreateLogger<SendErrorReportCommandHandler>());
    }
}

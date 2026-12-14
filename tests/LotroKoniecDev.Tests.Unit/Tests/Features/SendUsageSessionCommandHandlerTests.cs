using LotroKoniecDev.Application.Abstractions;
using LotroKoniecDev.Application.Features.UsageStatistics;
using LotroKoniecDev.Domain.Core.Errors;
using LotroKoniecDev.Domain.Core.Monads;
using LotroKoniecDev.Primitives.Enums;
using LotroKoniecDev.Tests.Shared;
using Microsoft.Extensions.Logging;

namespace LotroKoniecDev.Tests.Unit.Tests.Features;

public sealed class SendUsageSessionCommandHandlerTests : IDisposable
{
    private static readonly DateTimeOffset StartedAt = new(2026, 12, 14, 10, 0, 0, TimeSpan.Zero);

    private static readonly UsageSessionUpdate Update = new(
        Guid.NewGuid(), Guid.NewGuid(), Init: true, StartedAt, StartedAt, UsageSessionStatus.Ok, Errors: 0, "0.4.0");

    private readonly IUsageSessionSender _sender = Substitute.For<IUsageSessionSender>();
    private readonly CapturingLoggerFactory _loggerFactory = new();
    private readonly SendUsageSessionCommandHandler _sut;

    public static TheoryData<string, UsageSessionUpdate?> InvalidUpdates() => new()
    {
        { "no update", null },
        { "no session id", Update with { SessionId = Guid.Empty } },
        { "no installation id", Update with { InstallationId = Guid.Empty } },
        { "no version", Update with { AppVersion = string.Empty } },
        { "a status Sentry does not know", Update with { Status = (UsageSessionStatus)42 } },
        { "fewer than no errors", Update with { Errors = -1 } },
        { "an end before the start", Update with { Timestamp = StartedAt.AddSeconds(-1) } }
    };

    public void Dispose() => _loggerFactory.Dispose();

    [Theory]
    [MemberData(nameof(InvalidUpdates))]
    public async Task Handle_AnInvalidUpdate_FailsAndNothingLeavesTheComputer(string reason, UsageSessionUpdate? update)
    {
        // Act
        Result result = await _sut.Handle(new SendUsageSessionCommand(update!), CancellationToken.None);

        // Assert
        result.IsFailure.ShouldBeTrue(reason);
        result.Error.Type.ShouldBe(ErrorType.Validation);
        await _sender.DidNotReceiveWithAnyArgs().SendAsync(default!, default);
    }

    [Theory]
    [InlineData(UsageSessionStatus.Ok, 0)]
    [InlineData(UsageSessionStatus.Exited, 0)]
    [InlineData(UsageSessionStatus.Crashed, 1)]
    [InlineData(UsageSessionStatus.Abnormal, 0)]
    public async Task Handle_AValidUpdate_IsSent(UsageSessionStatus status, int errors)
    {
        // Arrange
        UsageSessionUpdate update = Update with { Status = status, Errors = errors, Timestamp = StartedAt };
        _sender.SendAsync(update, Arg.Any<CancellationToken>()).Returns(Result.Success());

        // Act
        Result result = await _sut.Handle(new SendUsageSessionCommand(update), CancellationToken.None);

        // Assert
        result.IsSuccess.ShouldBeTrue();
    }

    [Fact]
    public async Task Handle_TheReceiverRefuses_GivesItsErrorBack()
    {
        // Arrange
        _sender.SendAsync(Update, Arg.Any<CancellationToken>()).Returns(Result.Failure(DomainErrors.ErrorReport.LimitReached));

        // Act
        Result result = await _sut.Handle(new SendUsageSessionCommand(Update), CancellationToken.None);

        // Assert
        result.Error.Code.ShouldBe(DomainErrors.ErrorReport.LimitReachedCode);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Handle_AnyAnswer_LogsAtDebugBecauseItComesAtEveryStart(bool sent)
    {
        // Arrange
        _sender.SendAsync(Update, Arg.Any<CancellationToken>())
            .Returns(sent ? Result.Success() : Result.Failure(DomainErrors.ErrorReport.NetworkError("no such host")));

        // Act
        await _sut.Handle(new SendUsageSessionCommand(Update), CancellationToken.None);

        // Assert
        _loggerFactory.Entries.ShouldHaveSingleItem().Level.ShouldBe(LogLevel.Debug);
    }

    [Fact]
    public async Task Handle_NullCommand_Throws()
    {
        await Should.ThrowAsync<ArgumentNullException>(() => _sut.Handle(null!, CancellationToken.None).AsTask());
    }

    public SendUsageSessionCommandHandlerTests()
    {
        _sut = new SendUsageSessionCommandHandler(
            _sender,
            new SendUsageSessionCommandValidator(),
            _loggerFactory.CreateLogger<SendUsageSessionCommandHandler>());
    }
}

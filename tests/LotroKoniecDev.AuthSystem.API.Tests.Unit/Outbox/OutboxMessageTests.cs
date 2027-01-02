using LotroKoniecDev.AuthSystem.Persistence.Outbox;
using Shouldly;

namespace LotroKoniecDev.AuthSystem.API.Tests.Unit.Outbox;

public sealed class OutboxMessageTests
{
    private const string Payload = """{"Email":"frodo@shire.me"}""";

    private static readonly DateTimeOffset OccurredOn = new(2027, 1, 2, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void ErasePayload_TheMessageIsSent_LeavesAnEmptyObject()
    {
        OutboxMessage message = OutboxMessage.Create("RegistrationRequested", Payload, OccurredOn);
        message.MarkAsProcessed(OccurredOn.AddSeconds(1));

        message.ErasePayload();

        message.Payload.ShouldBe("{}");
    }

    [Fact]
    public void ErasePayload_TheMessageStillWaits_ThrowsAndKeepsThePayload()
    {
        OutboxMessage message = OutboxMessage.Create("RegistrationRequested", Payload, OccurredOn);

        Should.Throw<InvalidOperationException>(message.ErasePayload);

        message.Payload.ShouldBe(Payload);
    }
}

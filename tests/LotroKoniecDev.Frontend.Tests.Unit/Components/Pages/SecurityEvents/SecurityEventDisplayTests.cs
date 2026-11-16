using System.Reflection;
using LotroKoniecDev.AuthSystem.Contracts.Features.SecurityEvents;
using LotroKoniecDev.Frontend.Components.Pages.SecurityEvents;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.SecurityEvents;

public sealed class SecurityEventDisplayTests
{
    public static TheoryData<string> Kinds { get; } = new(NamesIn(typeof(SecurityEventNames.Kinds)));

    public static TheoryData<string> Actors { get; } = new(NamesIn(typeof(SecurityEventNames.Actors)));

    public static TheoryData<string> Reasons { get; } = new(NamesIn(typeof(SecurityEventNames.Reasons)));

    [Theory]
    [MemberData(nameof(Kinds))]
    public void Kind_ForEveryNameTheServerSends_ShowsAPolishLabel(string kind) =>
        SecurityEventDisplay.Kind(kind).ShouldNotBe(kind);

    [Theory]
    [MemberData(nameof(Actors))]
    public void Actor_ForEveryNameTheServerSends_ShowsAPolishLabel(string actor) =>
        SecurityEventDisplay.Actor(actor).ShouldNotBe(actor);

    [Theory]
    [MemberData(nameof(Reasons))]
    public void Reason_ForEveryNameTheServerSends_ShowsAPolishLabel(string reason) =>
        SecurityEventDisplay.Reason(reason).ShouldNotBe(reason);

    [Fact]
    public void Kind_ForANameAddedOnTheServerFirst_ShowsTheNameItself() =>
        SecurityEventDisplay.Kind("SomethingNew").ShouldBe("SomethingNew");

    private static IEnumerable<string> NamesIn(Type constants) =>
        constants.GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral)
            .Select(field => (string)field.GetRawConstantValue()!);
}

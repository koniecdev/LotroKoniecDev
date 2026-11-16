using System.Reflection;
using LotroKoniecDev.AuthSystem.Contracts.Features.SecurityEvents;
using LotroKoniecDev.AuthSystem.Persistence.SecurityEvents;

namespace LotroKoniecDev.AuthSystem.API.Tests.Unit.SecurityEvents;

/// <summary>
/// The admin endpoint sends the stored names, and the website labels them from the contract's copy, so
/// the two lists must stay equal.
/// </summary>
public sealed class SecurityEventNamesParityTests
{
    [Fact]
    public void Kinds_ShouldMatchTheStoredKinds() =>
        NamesIn(typeof(SecurityEventNames.Kinds)).ShouldBe(StoredNames<SecurityEventKind>(), ignoreOrder: true);

    [Fact]
    public void Actors_ShouldMatchTheStoredActors() =>
        NamesIn(typeof(SecurityEventNames.Actors)).ShouldBe(StoredNames<SecurityEventActor>(), ignoreOrder: true);

    [Fact]
    public void Reasons_ShouldMatchTheStoredReasons() =>
        NamesIn(typeof(SecurityEventNames.Reasons)).ShouldBe(StoredNames<SecurityEventReason>(), ignoreOrder: true);

    private static string[] StoredNames<TEnum>() where TEnum : struct, Enum =>
        [.. Enum.GetNames<TEnum>().Where(name => name != "Unset")];

    private static string[] NamesIn(Type constants) =>
        [.. constants.GetFields(BindingFlags.Public | BindingFlags.Static)
            .Where(field => field.IsLiteral)
            .Select(field => (string)field.GetRawConstantValue()!)];
}

using LotroKoniecDev.TranslationSystem.Contracts.Glossary;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Contracts;

/// <summary>
/// The keys are pinned as text on purpose: they are the API's public option names (#1478).
/// </summary>
public sealed class GlossaryRequestTests
{
    private static readonly Guid EntryId = Guid.Parse("3f0c1f8e-6c0a-4f0e-9f61-1f3e3b6f7a10");

    [Theory]
    [InlineData(0, 1)]
    [InlineData(-5, 1)]
    [InlineData(7, 7)]
    public void Page_IsClampedToAtLeastOne(int input, int expected)
    {
        new ListGlossaryEntriesRequest(Page: input).Page.ShouldBe(expected);
        new ListGlossaryChangesRequest(Page: input).Page.ShouldBe(expected);
    }

    [Theory]
    [InlineData(0, 1)]
    [InlineData(101, 100)]
    [InlineData(50, 50)]
    public void PageSize_IsClampedBetweenOneAndHundred(int input, int expected)
    {
        new ListGlossaryEntriesRequest(PageSize: input).PageSize.ShouldBe(expected);
        new ListGlossaryChangesRequest(PageSize: input).PageSize.ShouldBe(expected);
    }

    [Fact]
    public void EntriesToQueryParameters_AtTheDefaults_WritesOnlyThePaging()
    {
        new ListGlossaryEntriesRequest(Search: " ").ToQueryParameters().ShouldBe(
        [
            new KeyValuePair<string, string?>("page", "1"),
            new KeyValuePair<string, string?>("pageSize", "100")
        ]);
    }

    [Fact]
    public void EntriesToQueryParameters_ForAnotherPage_KeepsTheSearch()
    {
        new ListGlossaryEntriesRequest(Search: "Stout-axe", PageSize: 25).ToQueryParameters(3).ShouldBe(
        [
            new KeyValuePair<string, string?>("search", "Stout-axe"),
            new KeyValuePair<string, string?>("page", "3"),
            new KeyValuePair<string, string?>("pageSize", "25")
        ]);
    }

    [Fact]
    public void ChangesToQueryParameters_AtTheDefaults_WritesOnlyThePaging()
    {
        new ListGlossaryChangesRequest().ToQueryParameters().ShouldBe(
        [
            new KeyValuePair<string, string?>("page", "1"),
            new KeyValuePair<string, string?>("pageSize", "50")
        ]);
    }

    [Fact]
    public void ChangesToQueryParameters_ForAnotherPage_KeepsTheEntry()
    {
        new ListGlossaryChangesRequest(EntryId: EntryId).ToQueryParameters(2).ShouldBe(
        [
            new KeyValuePair<string, string?>("entryId", "3f0c1f8e-6c0a-4f0e-9f61-1f3e3b6f7a10"),
            new KeyValuePair<string, string?>("page", "2"),
            new KeyValuePair<string, string?>("pageSize", "50")
        ]);
    }
}

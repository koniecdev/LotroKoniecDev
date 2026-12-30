using LotroKoniecDev.Frontend.Components.Pages.Translations;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.Translations;

/// <summary>An approve that an error stopped. The other wordings are pinned on the list and on the catalog entry.</summary>
public sealed class BulkApproveResultTests : BunitContext
{
    [Theory]
    [InlineData(100, 0, "Zanim wystąpił błąd, zatwierdzono 100 tłumaczeń.")]
    [InlineData(97, 3, "Zanim wystąpił błąd, zatwierdzono 97 tłumaczeń. Pominięto 3.")]
    [InlineData(0, 100, "Zanim wystąpił błąd, nie zatwierdzono żadnego tłumaczenia. Pominięto 100.")]
    public void Render_AfterAnError_SaysThatTheCountsAreFromBeforeItAndIsNoSuccess(int approved, int skipped, string expected)
    {
        IRenderedComponent<BulkApproveResult> component = Render<BulkApproveResult>(parameters => parameters
            .Add(result => result.Approved, approved)
            .Add(result => result.Skipped, skipped)
            .Add(result => result.Interrupted, true));

        component.Find("p").TextContent.ShouldBe(expected);
        component.FindAll(".status-success").ShouldBeEmpty();
        component.FindAll("code.ph-token").Count.ShouldBe(skipped > 0 ? 1 : 0);
    }
}

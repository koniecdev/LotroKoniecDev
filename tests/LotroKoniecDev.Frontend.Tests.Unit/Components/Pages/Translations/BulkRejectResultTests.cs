using LotroKoniecDev.Frontend.Components.Pages.Translations;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.Translations;

public sealed class BulkRejectResultTests : BunitContext
{
    [Theory]
    [InlineData(12, 0, 0, "Odesłano 12 tłumaczeń.", "status-success")]
    [InlineData(1, 0, 0, "Odesłano 1 tłumaczenie.", "status-success")]
    [InlineData(22, 1, 0, "Odesłano 22 tłumaczenia. Pominięto 1.", "status-success")]
    [InlineData(12, 3, 1, "Odesłano 12 tłumaczeń. Pominięto 3, w tym własne: 1.", "status-success")]
    [InlineData(0, 3, 3, "Nie odesłano żadnego tłumaczenia. Pominięto 3, w tym własne: 3.", "status-warning")]
    public void Render_ShouldSayHowManyWentBackAndHowManyWereSkipped(
        int rejected, int skipped, int skippedOwn, string expected, string tone)
    {
        IRenderedComponent<BulkRejectResult> component = Render<BulkRejectResult>(parameters => parameters
            .Add(result => result.Rejected, rejected)
            .Add(result => result.Skipped, skipped)
            .Add(result => result.SkippedOwn, skippedOwn));

        component.Find($".{tone} p").TextContent.ShouldBe(expected);
        component.FindAll("p").Count.ShouldBe(skipped > 0 ? 2 : 1);
    }
}

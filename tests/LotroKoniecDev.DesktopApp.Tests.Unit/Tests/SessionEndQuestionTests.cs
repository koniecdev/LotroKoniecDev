using LotroKoniecDev.DesktopApp.Presentation;

namespace LotroKoniecDev.DesktopApp.Tests.Unit.Tests;

public sealed class SessionEndQuestionTests
{
    [Fact]
    public void Holds_TheEndOfSessionQuestionDuringARun_SaysNo()
    {
        SessionEndQuestion.Holds(0x0011, isHolding: true).ShouldBeTrue();
    }

    [Fact]
    public void Holds_TheEndOfSessionQuestionWhenNothingRuns_LetsWindowsGoOn()
    {
        SessionEndQuestion.Holds(0x0011, isHolding: false).ShouldBeFalse();
    }

    [Theory]
    [InlineData(0x0010u)]
    [InlineData(0x0016u)]
    [InlineData(0x0002u)]
    public void Holds_AnyOtherMessageDuringARun_LeavesItToAvalonia(uint message)
    {
        // WM_CLOSE, WM_ENDSESSION and WM_DESTROY: the run's close refusal and Windows' own end handle them.
        SessionEndQuestion.Holds(message, isHolding: true).ShouldBeFalse();
    }
}

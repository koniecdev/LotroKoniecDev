using LotroKoniecDev.Frontend.Infrastructure.PageAddresses;

namespace LotroKoniecDev.Frontend.Tests.Unit.Infrastructure.PageAddresses;

public sealed class PageQueryTests
{
    /// <summary>A path can hold the characters of a query, because an entry's kind is text a reader typed.</summary>
    [Fact]
    public void Read_AnAddressWithNoQuery_TakesNoOptionFromItsPath()
    {
        PageQuery.Read("/catalog/Quest&search=axe/5").ShouldBeEmpty();
    }

    [Fact]
    public void Read_WithNoAddress_Throws()
    {
        Should.Throw<ArgumentNullException>(() => PageQuery.Read(null!)).ParamName.ShouldBe("uri");
    }
}

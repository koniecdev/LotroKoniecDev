using LotroKoniecDev.Frontend.Components.Pages.Catalog;
using LotroKoniecDev.Frontend.Infrastructure.HttpClients;
using LotroKoniecDev.TranslationSystem.Contracts.Common;
using Microsoft.AspNetCore.Mvc;

namespace LotroKoniecDev.Frontend.Tests.Unit.Components.Pages.Catalog;

/// <summary>What the page does with it is in <see cref="CatalogTests"/>.</summary>
public sealed class CatalogCategoriesTests
{
    private static readonly CatalogListQuery WithACategory = QueryOf("Shire");
    private static readonly ApiResult<CollectionResponse<string>> Failed = ApiResult.Failure<CollectionResponse<string>>(new ProblemDetails());

    [Fact]
    public void From_WithACategoryOfTheKind_KeepsTheQuery()
    {
        CatalogCategories categories = CatalogCategories.From(WithACategory, Loaded("Bree-land", "Shire"));

        categories.CheckedQuery.ShouldBe(WithACategory);
        categories.Options.ShouldBe(["Bree-land", "Shire"]);
        categories.Failed.ShouldBeFalse();
    }

    [Fact]
    public void From_WithACategoryOfAnotherKind_DropsItAndStartsAtTheFirstPage()
    {
        CatalogCategories categories = CatalogCategories.From(WithACategory, Loaded("Lore"));

        categories.CheckedQuery.ShouldBe(WithACategory.WithoutCategory());
        categories.CheckedQuery.Page.ShouldBe(1);
        categories.Options.ShouldBe(["Lore"]);
    }

    [Fact]
    public void From_WithNoCategory_KeepsTheQuery()
    {
        CatalogListQuery query = QueryOf(category: null);

        CatalogCategories categories = CatalogCategories.From(query, Loaded("Shire"));

        categories.CheckedQuery.ShouldBe(query);
    }

    [Theory]
    [InlineData("Shire", new[] { "Shire" })]
    [InlineData(null, new string[0])]
    public void From_WhenTheCategoriesFailed_KeepsTheQueryAndOffersOnlyItsCategory(string? category, string[] expectedOptions)
    {
        CatalogListQuery query = QueryOf(category);

        CatalogCategories categories = CatalogCategories.From(query, Failed);

        categories.CheckedQuery.ShouldBe(query);
        categories.Options.ShouldBe(expectedOptions);
        categories.Failed.ShouldBeTrue();
    }

    [Fact]
    public void From_WithNoQuery_Throws()
    {
        Should.Throw<ArgumentNullException>(() => CatalogCategories.From(null!, Failed)).ParamName.ShouldBe("query");
    }

    [Fact]
    public void From_WithNoAnswer_Throws()
    {
        Should.Throw<ArgumentNullException>(() => CatalogCategories.From(WithACategory, null!)).ParamName.ShouldBe("loaded");
    }

    private static CatalogListQuery QueryOf(string? category) =>
        CatalogListQuery.From(kind: null, category, search: null, progress: null, sort: null, page: "3", pageSize: null);

    private static ApiResult<CollectionResponse<string>> Loaded(params string[] categories) =>
        ApiResult.Success(new CollectionResponse<string> { Items = categories });
}

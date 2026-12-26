using System.Linq.Expressions;
using LotroKoniecDev.TranslationSystem.API.Extensions;

namespace LotroKoniecDev.TranslationSystem.API.Tests.Unit.Tests.Extensions;

public sealed class IQueryableExtensionsTests
{
    [Theory]
    [InlineData("name", "OrderBy Name, ThenBy Id")]
    [InlineData("name:desc,size", "OrderByDescending Name, ThenBy Size, ThenBy Id")]
    [InlineData("name:desc,name", "OrderByDescending Name, ThenBy Id")]
    [InlineData("size,name,size:desc,name:desc", "OrderBy Size, ThenBy Name, ThenBy Id")]
    [InlineData("name,NAME:desc, name ", "OrderBy Name, ThenBy Id")]
    [InlineData("unknown,other:desc,size,size:desc", "OrderBy Size, ThenBy Id")]
    [InlineData("name,unknown:desc,size", "OrderBy Name, ThenByDescending Size, ThenBy Id")]
    [InlineData("id:desc,name", "OrderByDescending Id, ThenBy Name")]
    [InlineData(",", "OrderBy Id")]
    [InlineData(":desc", "OrderBy Id")]
    public void ApplyMultipleSorting_WithAnyListOfKeys_ShouldOrderByEachColumnOnceWithTheUniqueKeyAmongThem(
        string sort,
        string expectedOrder)
    {
        // Arrange
        IQueryable<Item> items = Array.Empty<Item>().AsQueryable();

        // Act
        IQueryable<Item> sorted = items.ApplyMultipleSorting(sort, PropertyOf, item => item.Id);

        // Assert
        string.Join(", ", OrderingsOf(sorted)).ShouldBe(expectedOrder);
    }

    /// <summary>An unknown key falls back to <c>Size</c>, as each list falls back to its own default.</summary>
    private static Expression<Func<Item, object>> PropertyOf(string key) =>
        key.ToUpperInvariant() switch
        {
            "ID" => item => item.Id,
            "NAME" => item => item.Name,
            _ => item => item.Size
        };

    private static IEnumerable<string> OrderingsOf(IQueryable<Item> query)
    {
        Stack<string> orderings = new();
        Expression expression = query.Expression;
        while (expression is MethodCallExpression { Arguments: [Expression source, UnaryExpression { Operand: LambdaExpression key }] } call)
        {
            Expression property = key.Body is UnaryExpression { NodeType: ExpressionType.Convert } boxed ? boxed.Operand : key.Body;
            orderings.Push($"{call.Method.Name} {((MemberExpression)property).Member.Name}");
            expression = source;
        }

        return orderings;
    }

    private sealed record Item(int Id, string Name, int Size);
}

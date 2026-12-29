using System.Linq.Expressions;
using LotroKoniecDev.TranslationSystem.API.QueriesSorting;
using Microsoft.EntityFrameworkCore.Query;

namespace LotroKoniecDev.TranslationSystem.API.Extensions;

internal static class IQueryableExtensions
{
    extension<TAggregate>(IQueryable<TAggregate> query)
    {
        /// <summary>
        /// The start is computed in 64 bits and capped: a huge page number overflows 32 bits, PostgreSQL
        /// refuses the negative offset, and the caller would get a 500 instead of an empty page (#1496).
        /// </summary>
        public IQueryable<TAggregate> ApplyPagination(int page, int pageSize)
        {
            long start = (page - 1L) * pageSize;

            query = query
                .Skip((int)Math.Min(start, int.MaxValue))
                .Take(pageSize);

            return query;
        }

        /// <summary>
        /// The order always holds the unique <paramref name="tiebreaker"/>: ordered only by keys that repeat,
        /// PostgreSQL may order equal rows differently per page and show a row twice or not at all. With a
        /// sort that names no key the tiebreakers are the only order.
        /// </summary>
        public IQueryable<TAggregate> ApplyMultipleSorting(
            string? sort,
            Func<string, Expression<Func<TAggregate, object>>> propertySelector,
            Expression<Func<TAggregate, object>> tiebreaker,
            params Expression<Func<TAggregate, object>>[] additionalTiebreakers)
            => query.ApplyMultipleSorting(
                sort,
                propertyName => new SortKey<TAggregate>(propertySelector(propertyName)),
                new SortKey<TAggregate>(tiebreaker),
                [.. additionalTiebreakers.Select(property => new SortKey<TAggregate>(property))]);

        /// <summary>
        /// For a list with a key that some rows have no value for. One of the tiebreakers must be unique, for the
        /// same reason as above.
        /// </summary>
        public IQueryable<TAggregate> ApplyMultipleSorting(
            string? sort,
            Func<string, SortKey<TAggregate>> keySelector,
            SortKey<TAggregate> tiebreaker,
            params SortKey<TAggregate>[] additionalTiebreakers)
        {
            // A second ordering by the same column never changes the order, so each column goes into the query once.
            List<(Expression<Func<TAggregate, object>> Property, bool Ascending)> orderings = SortParser.Parse(sort)
                .Select(sortItem => (
                    Key: keySelector(sortItem.PropertyName),
                    Ascending: sortItem.Operand is SortOperand.Asc))
                .Concat(additionalTiebreakers.Prepend(tiebreaker).Select(key => (Key: key, Ascending: true)))
                .DistinctBy(ordering => ordering.Key.Property, ExpressionEqualityComparer.Instance)
                .SelectMany(ordering => OrderingsOf(ordering.Key, ordering.Ascending))
                .ToList();

            (Expression<Func<TAggregate, object>> firstProperty, bool firstAscending) = orderings[0];
            IOrderedQueryable<TAggregate> ordered = firstAscending
                ? query.OrderBy(firstProperty)
                : query.OrderByDescending(firstProperty);

            foreach ((Expression<Func<TAggregate, object>> property, bool ascending) in orderings.Skip(1))
            {
                ordered = ascending
                    ? ordered.ThenBy(property)
                    : ordered.ThenByDescending(property);
            }

            return ordered;
        }
    }

    /// <summary>
    /// False sorts before true, so the condition moves the rows with no value to the end of a descending order. An
    /// ascending one has them there already, and without the condition it can use an index.
    /// </summary>
    private static IEnumerable<(Expression<Func<TAggregate, object>> Property, bool Ascending)> OrderingsOf<TAggregate>(
        SortKey<TAggregate> key,
        bool ascending) =>
        !ascending && key.HasNoValue is { } hasNoValue
            ? [(hasNoValue, true), (key.Property, ascending)]
            : [(key.Property, ascending)];
}

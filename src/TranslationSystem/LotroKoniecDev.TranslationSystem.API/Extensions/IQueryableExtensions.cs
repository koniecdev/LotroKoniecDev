using System.Linq.Expressions;
using LotroKoniecDev.TranslationSystem.API.QueriesSorting;
using Microsoft.EntityFrameworkCore.Query;

namespace LotroKoniecDev.TranslationSystem.API.Extensions;

internal static class IQueryableExtensions
{
    extension<TAggregate>(IQueryable<TAggregate> query)
    {
        public IQueryable<TAggregate> ApplyPagination(int page, int pageSize)
        {
            query = query
                .Skip((page - 1) * pageSize)
                .Take(pageSize);

            return query;
        }

        /// <summary>
        /// The unique <paramref name="tiebreaker"/> always goes last: ordered only by keys that repeat,
        /// PostgreSQL may order equal rows differently per page and show a row twice or not at all. With
        /// an empty or malformed sort the tiebreaker is the only order.
        /// </summary>
        public IQueryable<TAggregate> ApplyMultipleSorting(
            string sort,
            Func<string, Expression<Func<TAggregate, object>>> propertySelector,
            Expression<Func<TAggregate, object>> tiebreaker,
            params Expression<Func<TAggregate, object>>[] additionalTiebreakers)
        {
            // A second key for the same column never changes the order, so each column goes into the query once.
            List<(Expression<Func<TAggregate, object>> Property, bool Ascending)> sortKeys = SortParser.Parse(sort)
                .Select(sortItem => (
                    Property: propertySelector(sortItem.PropertyName),
                    Ascending: sortItem.Operand is SortOperand.Asc))
                .DistinctBy(sortKey => sortKey.Property, ExpressionEqualityComparer.Instance)
                .ToList();

            for (int i = 0; i < sortKeys.Count; i++)
            {
                (Expression<Func<TAggregate, object>> property, bool ascending) = sortKeys[i];

                query = i == 0
                    ? query.ApplySorting(property, ascending)
                    : query.ApplyThenSorting(property, ascending);
            }

            foreach (Expression<Func<TAggregate, object>> uniqueKey in additionalTiebreakers.Prepend(tiebreaker))
            {
                query = query is IOrderedQueryable<TAggregate> orderedQuery
                    ? orderedQuery.ThenBy(uniqueKey)
                    : query.OrderBy(uniqueKey);
            }

            return query;
        }

        private IQueryable<TAggregate> ApplySorting(
            Expression<Func<TAggregate, object>>? orderByExpression,
            bool ascending)
        {
            if (orderByExpression is null)
            {
                return query;
            }

            return ascending
                ? query.OrderBy(orderByExpression)
                : query.OrderByDescending(orderByExpression);
        }

        private IQueryable<TAggregate> ApplyThenSorting(
            Expression<Func<TAggregate, object>>? orderByExpression,
            bool ascending)
        {
            if (orderByExpression is null || query is not IOrderedQueryable<TAggregate> orderedQueryable)
            {
                return query;
            }

            return ascending
                ? orderedQueryable.ThenBy(orderByExpression)
                : orderedQueryable.ThenByDescending(orderByExpression);
        }
    }
}

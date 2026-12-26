using System.Linq.Expressions;
using LotroKoniecDev.TranslationSystem.API.QueriesSorting;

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
            List<SortItem> sortItems = SortParser.Parse(sort).ToList();

            for (int i = 0; i < sortItems.Count; i++)
            {
                SortItem sortItem = sortItems[i];
                Expression<Func<TAggregate, object>> sortExpression = propertySelector(sortItem.PropertyName);

                query = i == 0
                    ? query.ApplySorting(sortExpression, sortItem.Operand is SortOperand.Asc)
                    : query.ApplyThenSorting(sortExpression, sortItem.Operand is SortOperand.Asc);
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

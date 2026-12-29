using System.Linq.Expressions;

namespace LotroKoniecDev.TranslationSystem.API.QueriesSorting;

/// <param name="HasNoValue">
/// True for exactly the rows whose <paramref name="Property"/> is null, so they come last in both directions.
/// PostgreSQL alone puts a null last in an ascending order and first in a descending one. Leave it out for a key
/// that is never null.
/// </param>
internal sealed record SortKey<TAggregate>(
    Expression<Func<TAggregate, object>> Property,
    Expression<Func<TAggregate, object>>? HasNoValue = null);

using System.Linq.Expressions;

namespace LotroKoniecDev.TranslationSystem.API.QueriesSorting;

/// <param name="HasNoValue">
/// The rows it names come after all others in both directions. Without it PostgreSQL puts a null first in a
/// descending order. Leave it out for a column that always has a value.
/// </param>
internal sealed record SortKey<TAggregate>(
    Expression<Func<TAggregate, object>> Property,
    Expression<Func<TAggregate, object>>? HasNoValue = null);

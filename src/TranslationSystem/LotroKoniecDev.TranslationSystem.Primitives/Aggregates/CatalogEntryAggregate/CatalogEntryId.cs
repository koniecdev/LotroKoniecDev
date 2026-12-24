using System.Text.Json.Serialization;
using LotroKoniecDev.SharedKernel.Guards;
using LotroKoniecDev.SharedKernel.StronglyTypedIds.Common;
using LotroKoniecDev.SharedKernel.StronglyTypedIds.Json;

namespace LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CatalogEntryAggregate;

/// <summary>
/// Our own id of a catalog entry. Every import gives new ids, so nothing outside the catalog stores
/// one (ADR-0086).
/// </summary>
[JsonConverter(typeof(StronglyTypedIdJsonConverter<CatalogEntryId>))]
public readonly record struct CatalogEntryId : IStronglyTypedId<CatalogEntryId>
{
    public static readonly CatalogEntryId Empty = default;

    public Guid Value { get; }

    public override string ToString() => Value.ToString();

    public static CatalogEntryId Create() => new(Guid.CreateVersion7());

    public static CatalogEntryId Create(Guid id)
    {
        Ensure.NotEmpty(id);
        return new CatalogEntryId(id);
    }

    public static CatalogEntryId FromValue(Guid id) => new(id);

    private CatalogEntryId(Guid value)
    {
        Value = value;
    }
}

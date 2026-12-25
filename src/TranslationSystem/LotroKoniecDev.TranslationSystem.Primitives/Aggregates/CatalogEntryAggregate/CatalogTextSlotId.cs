using System.Text.Json.Serialization;
using LotroKoniecDev.SharedKernel.Guards;
using LotroKoniecDev.SharedKernel.StronglyTypedIds.Common;
using LotroKoniecDev.SharedKernel.StronglyTypedIds.Json;

namespace LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CatalogEntryAggregate;

[JsonConverter(typeof(StronglyTypedIdJsonConverter<CatalogTextSlotId>))]
public readonly record struct CatalogTextSlotId : IStronglyTypedId<CatalogTextSlotId>
{
    public static readonly CatalogTextSlotId Empty = default;

    public Guid Value { get; }

    public override string ToString() => Value.ToString();

    public static CatalogTextSlotId Create() => new(Guid.CreateVersion7());

    public static CatalogTextSlotId Create(Guid id)
    {
        Ensure.NotEmpty(id);
        return new CatalogTextSlotId(id);
    }

    public static CatalogTextSlotId FromValue(Guid id) => new(id);

    private CatalogTextSlotId(Guid value)
    {
        Value = value;
    }
}

using System.Text.Json.Serialization;
using LotroKoniecDev.SharedKernel.Guards;
using LotroKoniecDev.SharedKernel.StronglyTypedIds.Common;
using LotroKoniecDev.SharedKernel.StronglyTypedIds.Json;

namespace LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;

[JsonConverter(typeof(StronglyTypedIdJsonConverter<GlossaryChangeId>))]
public readonly record struct GlossaryChangeId : IStronglyTypedId<GlossaryChangeId>
{
    public static readonly GlossaryChangeId Empty = default;

    public Guid Value { get; }

    public override string ToString() => Value.ToString();

    public static GlossaryChangeId Create() => new(Guid.CreateVersion7());

    public static GlossaryChangeId Create(Guid id)
    {
        Ensure.NotEmpty(id);
        return new GlossaryChangeId(id);
    }

    public static GlossaryChangeId FromValue(Guid id) => new(id);

    private GlossaryChangeId(Guid value)
    {
        Value = value;
    }
}

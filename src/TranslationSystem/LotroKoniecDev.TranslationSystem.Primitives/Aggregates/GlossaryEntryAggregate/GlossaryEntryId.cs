using System.Text.Json.Serialization;
using LotroKoniecDev.SharedKernel.Guards;
using LotroKoniecDev.SharedKernel.StronglyTypedIds.Common;
using LotroKoniecDev.SharedKernel.StronglyTypedIds.Json;

namespace LotroKoniecDev.TranslationSystem.Primitives.Aggregates.GlossaryEntryAggregate;

[JsonConverter(typeof(StronglyTypedIdJsonConverter<GlossaryEntryId>))]
public readonly record struct GlossaryEntryId : IStronglyTypedId<GlossaryEntryId>
{
    public static readonly GlossaryEntryId Empty = default;

    public Guid Value { get; }

    private GlossaryEntryId(Guid value)
    {
        Value = value;
    }

    public static GlossaryEntryId Create() => new(Guid.CreateVersion7());

    public static GlossaryEntryId Create(Guid id)
    {
        Ensure.NotEmpty(id);
        return new GlossaryEntryId(id);
    }

    public static GlossaryEntryId FromValue(Guid id) => new(id);

    public override string ToString() => Value.ToString();
}

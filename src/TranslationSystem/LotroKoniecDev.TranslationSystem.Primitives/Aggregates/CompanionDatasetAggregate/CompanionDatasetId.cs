using System.Text.Json.Serialization;
using LotroKoniecDev.SharedKernel.Guards;
using LotroKoniecDev.SharedKernel.StronglyTypedIds.Common;
using LotroKoniecDev.SharedKernel.StronglyTypedIds.Json;

namespace LotroKoniecDev.TranslationSystem.Primitives.Aggregates.CompanionDatasetAggregate;

[JsonConverter(typeof(StronglyTypedIdJsonConverter<CompanionDatasetId>))]
public readonly record struct CompanionDatasetId : IStronglyTypedId<CompanionDatasetId>
{
    public static readonly CompanionDatasetId Empty = default;

    public Guid Value { get; }

    public override string ToString() => Value.ToString();

    public static CompanionDatasetId Create() => new(Guid.CreateVersion7());

    public static CompanionDatasetId Create(Guid id)
    {
        Ensure.NotEmpty(id);
        return new CompanionDatasetId(id);
    }

    public static CompanionDatasetId FromValue(Guid id) => new(id);

    private CompanionDatasetId(Guid value)
    {
        Value = value;
    }
}

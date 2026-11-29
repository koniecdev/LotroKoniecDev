using System.Text.Json.Serialization;
using LotroKoniecDev.SharedKernel.Guards;
using LotroKoniecDev.SharedKernel.StronglyTypedIds.Common;
using LotroKoniecDev.SharedKernel.StronglyTypedIds.Json;

namespace LotroKoniecDev.TranslationSystem.Primitives.Aggregates.TranslationProposalAggregate;

[JsonConverter(typeof(StronglyTypedIdJsonConverter<TranslationProposalId>))]
public readonly record struct TranslationProposalId : IStronglyTypedId<TranslationProposalId>
{
    public static readonly TranslationProposalId Empty = default;

    public Guid Value { get; }

    private TranslationProposalId(Guid value)
    {
        Value = value;
    }

    public static TranslationProposalId Create() => new(Guid.CreateVersion7());

    public static TranslationProposalId Create(Guid id)
    {
        Ensure.NotEmpty(id);
        return new TranslationProposalId(id);
    }

    public static TranslationProposalId FromValue(Guid id) => new(id);

    public override string ToString() => Value.ToString();
}

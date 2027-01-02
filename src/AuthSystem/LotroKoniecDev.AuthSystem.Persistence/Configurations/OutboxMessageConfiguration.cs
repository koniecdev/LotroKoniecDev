using LotroKoniecDev.AuthSystem.Persistence.Outbox;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LotroKoniecDev.AuthSystem.Persistence.Configurations;

internal sealed class OutboxMessageConfiguration : IEntityTypeConfiguration<OutboxMessage>
{
    public void Configure(EntityTypeBuilder<OutboxMessage> builder)
    {
        builder.ToTable("OutboxMessages");

        builder.HasKey(message => message.Id);

        // Id, Type and OccurredOn are get-only, so EF Core maps each one only through its own Property()
        // call. Delete a call that looks empty and the next migration drops the column.
        builder.Property(message => message.Id)
            .ValueGeneratedNever();

        builder.Property(message => message.Type)
            .HasMaxLength(OutboxMessage.TypeMaxLength);

        // text, not jsonb: an unsent row must hold the exact bytes that go on the wire, and a sent one keeps
        // them until it is cut (ADR-0065, ADR-0093). jsonb reorders keys and drops whitespace and
        // duplicates, and its validation would only catch errors System.Text.Json cannot make.
        builder.Property(message => message.Payload);

        builder.Property(message => message.OccurredOn);

        builder.Property(message => message.LastError)
            .HasMaxLength(OutboxMessage.LastErrorMaxLength);


        builder.HasIndex(message => message.OccurredOn)
            .HasDatabaseName("IX_OutboxMessages_Unprocessed")
            .HasFilter($"\"{nameof(OutboxMessage.ProcessedOn)}\" IS NULL");
    }
}

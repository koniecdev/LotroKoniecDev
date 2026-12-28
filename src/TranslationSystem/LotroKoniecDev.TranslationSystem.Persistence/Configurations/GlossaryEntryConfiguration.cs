using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Persistence.Consts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LotroKoniecDev.TranslationSystem.Persistence.Configurations;

internal sealed class GlossaryEntryConfiguration : IEntityTypeConfiguration<GlossaryEntry>
{
    private const string ConcurrencyTokenColumn = "xmin";
    private const string ConcurrencyTokenType = "xid";

    public void Configure(EntityTypeBuilder<GlossaryEntry> builder)
    {
        builder.ToTable("GlossaryEntries");

        // Two writes at the same moment: the second one is refused, and its handler loads the entry again.
        // HasColumnType is needed because no convention maps "xid".
        builder.Property<uint>(ConcurrencyTokenColumn)
            .HasColumnName(ConcurrencyTokenColumn)
            .HasColumnType(ConcurrencyTokenType)
            .ValueGeneratedOnAddOrUpdate()
            .IsConcurrencyToken();

        builder.Property(entry => entry.Id)
            .ValueGeneratedNever();

        builder.ComplexProperty(entry => entry.EnglishTerm, termBuilder =>
            termBuilder.Property(term => term.Value)
                .HasColumnName(nameof(GlossaryEntry.EnglishTerm))
                .HasMaxLength(GlossaryEnglishTerm.MaxLength));

        // A converter, not ComplexProperty, because this column shares the unique index below with another
        // column (ADR-0079).
        builder.Property(entry => entry.PolishTerm)
            .HasConversion(term => term.Value, value => GlossaryPolishTerm.Create(value).Value)
            .HasMaxLength(GlossaryPolishTerm.MaxLength);

        builder.ComplexProperty(entry => entry.Note, noteBuilder =>
        {
            noteBuilder.IsRequired(false);
            noteBuilder.Property(note => note.Value)
                .HasColumnName(nameof(GlossaryEntry.Note))
                .HasMaxLength(GlossaryNote.MaxLength);
        });

        builder.ComplexProperty(entry => entry.OtherPolishForms, formsBuilder =>
        {
            formsBuilder.Ignore(forms => forms.Forms);
            formsBuilder.Property(forms => forms.Value)
                .HasColumnName(nameof(GlossaryEntry.OtherPolishForms))
                .HasMaxLength(GlossaryOtherPolishForms.MaxLength);
        });

        builder.Property(entry => entry.MatchText)
            .HasMaxLength(GlossaryEnglishTerm.MaxLength);

        // Only for the save of the new changes, so no AutoInclude: a load leaves the list empty (ADR-0079 §5).
        // Restrict, because the history must keep its entry. With EF's default, Cascade, a list that loses a
        // change would also delete its row.
        builder.HasMany(entry => entry.NewChanges)
            .WithOne()
            .HasForeignKey(change => change.EntryId)
            .OnDelete(DeleteBehavior.Restrict);

        // One live entry per pair; a removed one does not block the same pair again. The match text also
        // serves the list's order.
        builder.HasIndex(entry => new { entry.MatchText, entry.PolishTerm })
            .IsUnique()
            .HasFilter($"NOT \"{nameof(GlossaryEntry.IsRemoved)}\"")
            .HasDatabaseName(GlossaryEntryIndexNames.OneEntryPerPair);
    }
}

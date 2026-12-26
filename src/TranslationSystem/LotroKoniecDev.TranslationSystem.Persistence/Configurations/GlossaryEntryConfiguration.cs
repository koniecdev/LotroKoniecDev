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

        // Two changes at the same moment: the second one gets a 409, as on a translation row.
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

        builder.Property(entry => entry.LatestChangeId)
            .HasColumnName(nameof(GlossaryEntry.LatestChangeId));

        builder.HasOne(entry => entry.LatestChange)
            .WithMany()
            .HasForeignKey(entry => entry.LatestChangeId)
            .OnDelete(DeleteBehavior.Restrict);

        // Every load brings the change that the entry points at (ADR-0079 §1). The older ones are the
        // history, and no rule of the entry reads them (§5).
        builder.Navigation(entry => entry.LatestChange).AutoInclude();

        // One live entry per pair; a removed one does not block the same pair again. The match text also
        // serves the list's order.
        builder.HasIndex(entry => new { entry.MatchText, entry.PolishTerm })
            .IsUnique()
            .HasFilter($"NOT \"{nameof(GlossaryEntry.IsRemoved)}\"")
            .HasDatabaseName(GlossaryEntryIndexNames.OneEntryPerPair);
    }
}

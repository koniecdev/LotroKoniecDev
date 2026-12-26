using System.Linq.Expressions;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.TranslatorAggregate.Entities;
using LotroKoniecDev.TranslationSystem.Persistence.Consts;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Builders;

namespace LotroKoniecDev.TranslationSystem.Persistence.Configurations;

internal sealed class GlossaryChangeConfiguration : IEntityTypeConfiguration<GlossaryChange>
{
    public void Configure(EntityTypeBuilder<GlossaryChange> builder)
    {
        builder.ToTable("GlossaryChanges");

        builder.Property(change => change.Id)
            .ValueGeneratedNever();

        // No foreign key, the one exception to ADR-0079 §2: the entry points at its latest change, and EF
        // cannot insert a new entry and its first change when the keys go both ways (ADR-0090).
        builder.Property(change => change.EntryId)
            .HasColumnName(nameof(GlossaryChange.EntryId));

        builder.Property(change => change.Kind)
            .HasConversion<string>()
            .HasMaxLength(EnumConsts.MaxLength);

        // A get-only property. EF Core skips it unless it is mapped here.
        builder.Property(change => change.ChangedAt);

        // By id only (ADR-0079 §2). Restrict, because the history must keep its author; an erased account
        // keeps its profile row (ADR-0065).
        builder.Property(change => change.AuthorId)
            .HasColumnName(nameof(GlossaryChange.AuthorId));

        builder.HasOne<Translator>()
            .WithMany()
            .HasForeignKey(change => change.AuthorId)
            .OnDelete(DeleteBehavior.Restrict);

        ConfigureText(builder, change => change.Before, nameof(GlossaryChange.Before));
        ConfigureText(builder, change => change.After, nameof(GlossaryChange.After));

        // The history of one entry and of the whole glossary, newest first.
        builder.HasIndex(change => new { change.EntryId, change.ChangedAt });
        builder.HasIndex(change => change.ChangedAt);
    }

    private static void ConfigureText(
        EntityTypeBuilder<GlossaryChange> builder,
        Expression<Func<GlossaryChange, GlossaryEntryText?>> text,
        string columnPrefix)
    {
        builder.ComplexProperty(text, textBuilder =>
        {
            textBuilder.IsRequired(false);

            textBuilder.ComplexProperty(value => value!.EnglishTerm, termBuilder =>
                termBuilder.Property(term => term.Value)
                    .HasColumnName(columnPrefix + nameof(GlossaryEntryText.EnglishTerm))
                    .HasMaxLength(GlossaryEnglishTerm.MaxLength));

            textBuilder.ComplexProperty(value => value!.PolishTerm, termBuilder =>
                termBuilder.Property(term => term.Value)
                    .HasColumnName(columnPrefix + nameof(GlossaryEntryText.PolishTerm))
                    .HasMaxLength(GlossaryPolishTerm.MaxLength));

            textBuilder.ComplexProperty(value => value!.Note, noteBuilder =>
            {
                noteBuilder.IsRequired(false);
                noteBuilder.Property(note => note!.Value)
                    .HasColumnName(columnPrefix + nameof(GlossaryEntryText.Note))
                    .HasMaxLength(GlossaryNote.MaxLength);
            });

            textBuilder.ComplexProperty(value => value!.OtherPolishForms, formsBuilder =>
            {
                formsBuilder.Ignore(forms => forms.Forms);
                formsBuilder.Property(forms => forms.Value)
                    .HasColumnName(columnPrefix + nameof(GlossaryEntryText.OtherPolishForms))
                    .HasMaxLength(GlossaryOtherPolishForms.MaxLength);
            });

            textBuilder.Property(value => value!.WarnsWhenMissing)
                .HasColumnName(columnPrefix + nameof(GlossaryEntryText.WarnsWhenMissing));
        });
    }
}

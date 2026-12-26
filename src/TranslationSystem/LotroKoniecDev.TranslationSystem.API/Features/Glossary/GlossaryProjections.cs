using System.Linq.Expressions;
using LotroKoniecDev.TranslationSystem.Contracts.Glossary;
using LotroKoniecDev.TranslationSystem.Contracts.Translations;
using LotroKoniecDev.TranslationSystem.Domain.Aggregates.GlossaryEntryAggregate.ValueObjects;
using LotroKoniecDev.TranslationSystem.ReadModels.Aggregates.GlossaryEntryAggregate;

namespace LotroKoniecDev.TranslationSystem.API.Features.Glossary;

/// <summary>
/// The shared views of the glossary, so every slice that returns an entry builds it the same way.
/// </summary>
internal static class GlossaryProjections
{
    public static readonly Expression<Func<GlossaryEntryReadModel, GlossaryEntryResponse>> ToEntryResponse =
        entry => new GlossaryEntryResponse(
            entry.Id,
            entry.EnglishTerm,
            entry.PolishTerm,
            entry.Note,
            GlossaryOtherPolishForms.SplitForms(entry.OtherPolishForms),
            entry.WarnsWhenMissing,
            entry.LatestChangeId);

    /// <summary>
    /// A text is there when its English term is, because every entry has one.
    /// </summary>
    public static readonly Expression<Func<GlossaryChangeReadModel, GlossaryChangeResponse>> ToChangeResponse =
        change => new GlossaryChangeResponse(
            change.Id,
            change.EntryId,
            change.Kind,
            new TranslatorSummaryResponse(change.Author!.Id, change.Author.DisplayName),
            change.ChangedAt,
            change.BeforeEnglishTerm == null
                ? null
                : new GlossaryEntryTextResponse(
                    change.BeforeEnglishTerm,
                    change.BeforePolishTerm!,
                    change.BeforeNote,
                    GlossaryOtherPolishForms.SplitForms(change.BeforeOtherPolishForms!),
                    change.BeforeWarnsWhenMissing == true),
            change.AfterEnglishTerm == null
                ? null
                : new GlossaryEntryTextResponse(
                    change.AfterEnglishTerm,
                    change.AfterPolishTerm!,
                    change.AfterNote,
                    GlossaryOtherPolishForms.SplitForms(change.AfterOtherPolishForms!),
                    change.AfterWarnsWhenMissing == true));
}
